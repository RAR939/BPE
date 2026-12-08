using System.Collections.ObjectModel;
using System.Text.Json;
using ProcessEngine.Core.Definitions;

namespace ProcessEngine.Core.Execution;

public sealed class ProcessEngine
{
    public EngineResult Apply(ProcessGraph graph, ExecutionState state, EngineCommand command)
    {
        if (new GraphValidator().Validate(graph).Count != 0)
            return new(state, [], [], "invalid_definition");

        if (state.Status is not (ProcessStatus.Running or ProcessStatus.Paused))
            return new(state, [], [], "invalid_state");

        var execution = new CommandExecution(graph, state, command);
        return execution.TryApply()
            ? execution.ToResult()
            : new(state, [], [], "invalid_state");
    }

    private sealed class CommandExecution(ProcessGraph graph, ExecutionState state, EngineCommand command)
    {
        private readonly ILookup<string, Flow> outgoing = graph.Flows.Values
            .OrderBy(flow => flow.Id, StringComparer.Ordinal)
            .ToLookup(flow => flow.FromNodeId, StringComparer.Ordinal);
        private readonly ILookup<string, Flow> incoming = graph.Flows.Values
            .ToLookup(flow => flow.ToNodeId, StringComparer.Ordinal);

        private readonly List<Token> tokens = [.. state.Tokens];
        private readonly List<UserTask> tasks = [.. state.Tasks];
        private readonly Dictionary<string, JsonElement> results = new(state.Results, StringComparer.Ordinal);
        private readonly Dictionary<string, JobResult> deferred = new(state.JobResults, StringComparer.Ordinal);
        private readonly List<TransitionRecord> history = [];
        private readonly List<ServiceTaskJob> jobs = [];
        private ProcessStatus status = state.Status;
        private string? outcome = state.Outcome;
        private long sequence = state.LastSequence;

        public bool TryApply()
        {
            switch (command.Kind)
            {
                case CommandKind.Start when status == ProcessStatus.Running && sequence == 0 && tokens.Count == 0:
                    Record("Started");
                    Advance(outgoing[graph.StartNodeId].Single());
                    return true;

                case CommandKind.Pause when status == ProcessStatus.Running:
                    status = ProcessStatus.Paused;
                    Record("Paused");
                    return true;

                case CommandKind.Resume when status == ProcessStatus.Paused:
                    Resume();
                    return true;

                case CommandKind.Cancel:
                    Close(ProcessStatus.Cancelled, "Cancelled");
                    return true;

                case CommandKind.CompleteTask when status == ProcessStatus.Running:
                    return TryCompleteTask();

                case CommandKind.CompleteJob:
                case CommandKind.FailJob:
                    return TryAcceptJobResult();

                default:
                    return false;
            }
        }

        public EngineResult ToResult() => new(state with
        {
            Status = status,
            Results = new ReadOnlyDictionary<string, JsonElement>(results),
            Tokens = tokens.AsReadOnly(),
            Tasks = tasks.AsReadOnly(),
            JobResults = new ReadOnlyDictionary<string, JobResult>(deferred),
            Outcome = outcome,
            LastSequence = sequence
        }, history.AsReadOnly(), jobs.AsReadOnly());

        private void Resume()
        {
            status = ProcessStatus.Running;
            Record("Resumed");
            foreach (var jobId in deferred.Keys.Order(StringComparer.Ordinal).ToArray())
            {
                var token = FindWaitingJob(jobId)!;
                var result = deferred[jobId];
                deferred.Remove(jobId);
                FinishJob(token, result);

                if (status != ProcessStatus.Running)
                    break;
            }
        }

        private bool TryCompleteTask()
        {
            var index = tasks.FindIndex(task => task.Id == command.TaskId && task.Status == UserTaskStatus.Open);
            if (index < 0 || command.Result is not { ValueKind: JsonValueKind.Object } result)
                return false;

            var task = tasks[index];
            var token = tokens.Find(t => t.NodeId == task.NodeId && t.State == TokenState.WaitingTask);
            if (token is null)
                return false;

            var savedResult = result.Clone();
            tasks[index] = task with { Status = UserTaskStatus.Completed, Result = savedResult };
            results[task.NodeId] = savedResult;
            tokens.Remove(token);
            Record("TaskCompleted", task.NodeId, taskId: task.Id);
            Advance(outgoing[task.NodeId].Single());
            return true;
        }

        private bool TryAcceptJobResult()
        {
            if (command.JobId is not string jobId || deferred.ContainsKey(jobId) || FindWaitingJob(jobId) is not Token token)
                return false;

            JobResult result;
            if (command.Kind == CommandKind.FailJob)
                result = new(null, command.ErrorCode ?? "job_failed", command.ActorId);
            else if (command.Result is { ValueKind: JsonValueKind.Object } payload)
                result = new(payload.Clone(), null, command.ActorId);
            else
                return false;

            if (status == ProcessStatus.Paused)
                deferred.Add(jobId, result);
            else
                FinishJob(token, result);
            return true;
        }

        private Token? FindWaitingJob(string jobId) =>
            tokens.Find(token => token.State == TokenState.WaitingJob && WorkId(token.NodeId) == jobId);

        private void FinishJob(Token token, JobResult result)
        {
            if (result.ErrorCode is not null)
            {
                Close(ProcessStatus.Failed, "Failed", result.ActorId);
                return;
            }

            tokens.Remove(token);
            results[token.NodeId] = result.Result!.Value;
            Record("ServiceCompleted", token.NodeId, actorId: result.ActorId);
            Advance(outgoing[token.NodeId].Single(), result.ActorId);
        }

        private void Close(ProcessStatus terminalStatus, string kind, string? actorId = null)
        {
            status = terminalStatus;
            outcome = null;
            tokens.Clear();
            deferred.Clear();
            for (var index = 0; index < tasks.Count; index++)
            {
                if (tasks[index].Status == UserTaskStatus.Open)
                    tasks[index] = tasks[index] with { Status = UserTaskStatus.Cancelled };
            }
            Record(kind, actorId: actorId);
        }

        private void Advance(Flow first, string? actorId = null)
        {
            var pending = new Stack<Flow>();
            pending.Push(first);

            while (pending.TryPop(out var flow))
            {
                var node = graph.Nodes[flow.ToNodeId];
                Record("FlowTaken", from: flow.FromNodeId, to: node.Id, actorId: actorId);
                switch (node.Kind)
                {
                    case NodeKind.End:
                        outcome = node.Id;
                        status = ProcessStatus.Completed;
                        Record("Completed", actorId: actorId);
                        break;

                    case NodeKind.UserTask:
                        WaitForTask(node, flow.Id, actorId);
                        break;

                    case NodeKind.ServiceTask:
                        WaitForJob(node, flow.Id, actorId);
                        break;

                    case NodeKind.ExclusiveGateway:
                        pending.Push(ChooseFlow(node));
                        break;

                    case NodeKind.ParallelSplit:
                        // The stack visits the split's outgoing flows in ordinal ID order.
                        foreach (var branch in outgoing[node.Id].Reverse())
                            pending.Push(branch);
                        break;

                    case NodeKind.ParallelJoin:
                        if (ArriveAtJoin(node.Id, flow.Id))
                            pending.Push(outgoing[node.Id].Single());
                        break;
                }
            }
        }

        private void WaitForTask(Node node, string viaFlowId, string? actorId)
        {
            var taskId = WorkId(node.Id);
            tasks.Add(new(taskId, state.InstanceId, node.Id, node.AssigneeId!, UserTaskStatus.Open));
            tokens.Add(new(node.Id, viaFlowId, TokenState.WaitingTask));
            Record("TaskAssigned", node.Id, taskId: taskId, actorId: actorId);
        }

        private void WaitForJob(Node node, string viaFlowId, string? actorId)
        {
            var snapshot = new ReadOnlyDictionary<string, JsonElement>(new Dictionary<string, JsonElement>(results, StringComparer.Ordinal));
            jobs.Add(new(WorkId(node.Id), state.InstanceId, node.Id, node.ActionKey!, state.Input, snapshot));
            tokens.Add(new(node.Id, viaFlowId, TokenState.WaitingJob));
            Record("ServiceRequested", node.Id, actorId: actorId);
        }

        private bool ArriveAtJoin(string nodeId, string viaFlowId)
        {
            tokens.Add(new(nodeId, viaFlowId, TokenState.WaitingJoin));
            if (!incoming[nodeId].All(flow => tokens.Exists(token =>
                token.NodeId == nodeId && token.State == TokenState.WaitingJoin && token.ViaFlowId == flow.Id)))
                return false;

            tokens.RemoveAll(token => token.NodeId == nodeId && token.State == TokenState.WaitingJoin);
            return true;
        }

        private Flow ChooseFlow(Node gateway)
        {
            var candidates = outgoing[gateway.Id];
            foreach (var flow in candidates)
            {
                if (flow.Id != gateway.DefaultFlowId && Matches(flow.Condition!.Value))
                    return flow;
            }
            return candidates.Single(flow => flow.Id == gateway.DefaultFlowId);
        }

        private bool Matches(JsonElement condition) =>
            condition.TryGetProperty("all", out var all)
                ? all.EnumerateArray().All(MatchesEquality)
                : MatchesEquality(condition);

        private bool MatchesEquality(JsonElement condition)
        {
            // Validate has already checked the shape and syntax of this condition.
            var path = condition.GetProperty("field").GetString()!.Split('.');
            JsonElement value;
            int firstProperty;
            if (path[0] == "input")
            {
                value = state.Input;
                firstProperty = 1;
            }
            else
            {
                if (!results.TryGetValue(path[1], out value))
                    return false;
                firstProperty = 2;
            }

            for (var index = firstProperty; index < path.Length; index++)
            {
                if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(path[index], out var property))
                    return false;
                value = property;
            }
            return JsonElement.DeepEquals(value, condition.GetProperty("value"));
        }

        private string WorkId(string nodeId) => $"{state.InstanceId}:{nodeId}";

        private void Record(string kind, string? node = null, string? from = null, string? to = null,
            string? taskId = null, string? actorId = null) =>
            history.Add(new(++sequence, kind, command.At, actorId ?? command.ActorId, node, from, to, taskId, status));
    }
}
