using System.Text.Json;
using System.Xml.Linq;
using ProcessEngine.Core.Definitions;
using ProcessEngine.Core.Execution;
using Xunit;
using Engine = ProcessEngine.Core.Execution.ProcessEngine;

namespace ProcessEngine.Core.Tests;

public sealed class DepartmentApprovalTests
{
    private readonly Engine engine = new();
    private const string InstanceId = "request";
    private static readonly DateTimeOffset At = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true, true, "Approved")]
    [InlineData(false, true, "Rejected")]
    [InlineData(true, false, "Rejected")]
    public void Demo_waits_for_both_reviews(bool secretaryApproved, bool supervisorApproved, string expectedEnd)
    {
        var graph = DepartmentApproval();
        var started = Start(graph);
        var job = Assert.Single(started.NewJobs);
        Assert.Equal("request:ValidateRequest", job.JobId);
        Assert.Equal("validate-request", job.ActionKey);
        Assert.Equal("Thesis proposal", job.Input.GetProperty("title").GetString());
        Assert.Empty(started.State.Tasks);

        var validated = Apply(graph, started.State, new(CommandKind.CompleteJob, At, "system",
            JobId: job.JobId, Result: Json("""{"valid":true}""")));
        Assert.Equal(new[] { "secretary", "supervisor" }, validated.State.Tasks.Select(t => t.AssigneeId));
        Assert.Contains(validated.NewHistory, e => e.Kind == "ServiceCompleted" && e.NodeId == "ValidateRequest");

        var firstReview = CompleteReview(graph, validated.State, "SecretaryReview", "secretary", secretaryApproved);
        Assert.Equal(ProcessStatus.Running, firstReview.State.Status);
        Assert.Equal("SupervisorReview", Assert.Single(firstReview.State.Tasks, t => t.Status == UserTaskStatus.Open).NodeId);
        Assert.Contains(firstReview.State.Tokens, t => t.State == TokenState.WaitingJoin && t.ViaFlowId == "SecretaryDone");
        AssertRejected(engine.Apply(graph, firstReview.State, new(CommandKind.CompleteTask, At, "secretary",
            TaskId: "request:SecretaryReview", Result: Json("""{"approved":true}"""))), firstReview.State);

        var stored = JsonSerializer.Serialize(firstReview.State);
        var restored = JsonSerializer.Deserialize<ExecutionState>(stored);
        Assert.NotNull(restored);
        Assert.Contains(restored.Tokens, token => token.State == TokenState.WaitingJoin && token.ViaFlowId == "SecretaryDone");
        Assert.Equal(firstReview.State.LastSequence, restored.LastSequence);

        var finalReview = CompleteReview(graph, restored, "SupervisorReview", "supervisor", supervisorApproved);
        Assert.Equal(ProcessStatus.Completed, finalReview.State.Status);
        Assert.Equal(expectedEnd, finalReview.State.Outcome);
        Assert.Empty(finalReview.State.Tokens);
        Assert.Single(finalReview.NewHistory, h => h.Kind == "FlowTaken" && h.FromNodeId == "Join");
        Assert.Single(finalReview.NewHistory, h => h.Kind == "Completed");

        var history = started.NewHistory.Concat(validated.NewHistory).Concat(firstReview.NewHistory).Concat(finalReview.NewHistory).ToArray();
        Assert.Equal(Enumerable.Range(1, history.Length).Select(i => (long)i), history.Select(h => h.Sequence));
        Assert.Equal(history[^1].Sequence, finalReview.State.LastSequence);
        Assert.All(history, h => Assert.Equal(At, h.At));
    }

    [Theory]
    [InlineData("""{"valid":false}""")]
    [InlineData("""{"valid":"true"}""")]
    [InlineData("""{"Valid":true}""")]
    [InlineData("{}")]
    public void Missing_or_nonmatching_service_result_uses_default_path(string result)
    {
        var graph = DepartmentApproval();
        var started = Start(graph);
        var rejected = Apply(graph, started.State, new(CommandKind.CompleteJob, At, "system",
            JobId: Assert.Single(started.NewJobs).JobId, Result: Json(result)));

        Assert.Equal(ProcessStatus.Completed, rejected.State.Status);
        Assert.Equal("Rejected", rejected.State.Outcome);
        Assert.Empty(rejected.State.Tasks);
    }

    [Theory]
    [InlineData("""{"kind":"Exact"}""", @"""Exact""", "First")]
    [InlineData("""{"kind":"exact"}""", @"""Exact""", "Fallback")]
    [InlineData("""{"kind":null}""", @"""Exact""", "Fallback")]
    [InlineData("""{"kind":null}""", "null", "First")]
    [InlineData("{}", "null", "Fallback")]
    [InlineData("""{"kind":2e100}""", "20e99", "First")]
    [InlineData("""{"kind":9007199254740993}""", "9007199254740992", "Fallback")]
    public void Chooses_first_matching_flow_in_ordinal_order(string input, string expected, string outcome)
    {
        var condition = Json($$"""{"field":"input.kind","operator":"eq","value":{{expected}}}""");
        var graph = MakeGraph(
            [new("Start", NodeKind.Start), new("Decide", NodeKind.ExclusiveGateway, DefaultFlowId: "FallbackFlow"),
                new("First", NodeKind.End), new("Second", NodeKind.End), new("Fallback", NodeKind.End)],
            [new("Begin", "Start", "Decide"), new("aFlow", "Decide", "Second", condition),
                new("FallbackFlow", "Decide", "Fallback"), new("ZFlow", "Decide", "First", condition)]);

        Assert.Equal(outcome, Start(graph, Json(input)).State.Outcome);
    }

    [Fact]
    public void Paused_service_result_does_not_progress_until_resume()
    {
        var graph = DepartmentApproval();
        var started = Start(graph);
        var paused = Apply(graph, started.State, new(CommandKind.Pause, At, "student"));
        var result = new EngineCommand(CommandKind.CompleteJob, At, "system",
            JobId: Assert.Single(started.NewJobs).JobId, Result: Json("""{"valid":true}"""));

        var buffered = Apply(graph, paused.State, result);
        Assert.Equal(ProcessStatus.Paused, buffered.State.Status);
        Assert.Empty(buffered.State.Tasks);
        Assert.Empty(buffered.NewJobs);
        Assert.False(buffered.State.Results.ContainsKey("ValidateRequest"));
        Assert.Single(buffered.State.JobResults);
        AssertRejected(engine.Apply(graph, buffered.State, result), buffered.State);

        var storedState = JsonSerializer.Serialize(buffered.State);
        var restoredState = JsonSerializer.Deserialize<ExecutionState>(storedState);
        Assert.NotNull(restoredState);
        var resumed = Apply(graph, restoredState, new(CommandKind.Resume, At.AddMinutes(1), "student"));
        Assert.Equal(ProcessStatus.Running, resumed.State.Status);
        Assert.Equal(2, resumed.State.Tasks.Count);
        Assert.Empty(resumed.State.JobResults);
        Assert.True(resumed.State.Results["ValidateRequest"].GetProperty("valid").GetBoolean());
        Assert.Equal("Resumed", resumed.NewHistory[0].Kind);
        Assert.Equal("student", resumed.NewHistory[0].ActorId);
        Assert.Equal("system", Assert.Single(resumed.NewHistory, record => record.Kind == "ServiceCompleted").ActorId);
        Assert.All(resumed.NewHistory, record => Assert.Equal(At.AddMinutes(1), record.At));
    }

    [Fact]
    public void Resume_applies_buffered_jobs_in_job_id_order()
    {
        var graph = ParallelWith(secondIsUserTask: false);
        var started = Start(graph);
        var paused = Apply(graph, started.State, new(CommandKind.Pause, At, "student"));
        var z = Apply(graph, paused.State, new(CommandKind.CompleteJob, At, "system",
            JobId: "request:ZJob", Result: Json("""{"value":1}""")));
        var a = Apply(graph, z.State, new(CommandKind.CompleteJob, At, "system",
            JobId: "request:AJob", Result: Json("""{"value":2}""")));

        var resumed = Apply(graph, a.State, new(CommandKind.Resume, At, "student"));
        Assert.Equal(ProcessStatus.Completed, resumed.State.Status);
        Assert.Equal(new[] { "AJob", "ZJob" }, resumed.NewHistory.Where(h => h.Kind == "ServiceCompleted").Select(h => h.NodeId));
        Assert.Single(resumed.NewHistory, h => h.Kind == "FlowTaken" && h.FromNodeId == "Join");
    }

    [Fact]
    public void Resume_applies_buffered_failure_and_closes_open_tasks()
    {
        var graph = ParallelWith(secondIsUserTask: true);
        var started = Start(graph);
        var paused = Apply(graph, started.State, new(CommandKind.Pause, At, "student"));
        var failure = Apply(graph, paused.State, new(CommandKind.FailJob, At, "system",
            JobId: "request:ZJob", ErrorCode: "service_unavailable"));
        Assert.Equal(ProcessStatus.Paused, failure.State.Status);
        Assert.Equal(UserTaskStatus.Open, Assert.Single(failure.State.Tasks).Status);

        var resumed = Apply(graph, failure.State, new(CommandKind.Resume, At, "student"));
        Assert.Equal(ProcessStatus.Failed, resumed.State.Status);
        Assert.Equal(UserTaskStatus.Cancelled, Assert.Single(resumed.State.Tasks).Status);
        Assert.Empty(resumed.State.Tokens);
        Assert.Null(resumed.State.Outcome);
        Assert.Single(resumed.NewHistory, h => h.Kind == "Failed");
        AssertRejected(engine.Apply(graph, resumed.State, new(CommandKind.Cancel, At, "student")), resumed.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancel_closes_tasks_and_rejects_late_replies(bool pauseBeforeCancel)
    {
        var graph = ParallelWith(secondIsUserTask: true);
        var started = Start(graph);
        var state = pauseBeforeCancel
            ? Apply(graph, started.State, new(CommandKind.Pause, At, "student")).State
            : started.State;

        var cancelled = Apply(graph, state, new(CommandKind.Cancel, At, "student"));
        Assert.Equal(ProcessStatus.Cancelled, cancelled.State.Status);
        Assert.Equal(UserTaskStatus.Cancelled, Assert.Single(cancelled.State.Tasks).Status);
        Assert.Empty(cancelled.State.Tokens);
        Assert.Null(cancelled.State.Outcome);
        AssertRejected(engine.Apply(graph, cancelled.State, new(CommandKind.CompleteJob, At, "system",
            JobId: "request:ZJob", Result: Json("{}"))), cancelled.State);
        AssertRejected(engine.Apply(graph, cancelled.State, new(CommandKind.CompleteTask, At, "secretary",
            TaskId: "request:AJob", Result: Json("{}"))), cancelled.State);
    }

    private EngineResult Start(ProcessGraph graph, JsonElement? input = null)
    {
        var state = new ExecutionState(InstanceId, ProcessStatus.Running,
            input ?? Json("""{"title":"Thesis proposal","description":""}"""),
            new Dictionary<string, JsonElement>(), [], [], new Dictionary<string, JobResult>(), null, 0);
        return Apply(graph, state, new(CommandKind.Start, At, "student"));
    }

    private EngineResult CompleteReview(ProcessGraph graph, ExecutionState state, string node, string assignee, bool approved)
        => Apply(graph, state, new(CommandKind.CompleteTask, At, assignee,
            TaskId: InstanceId + ":" + node, Result: Json(approved ? """{"approved":true}""" : """{"approved":false}""")));

    private EngineResult Apply(ProcessGraph graph, ExecutionState state, EngineCommand command)
    {
        var result = engine.Apply(graph, state, command);
        Assert.Null(result.ErrorCode);
        return result;
    }

    private static void AssertRejected(EngineResult rejected, ExecutionState unchanged)
    {
        Assert.Equal("invalid_state", rejected.ErrorCode);
        Assert.Equal(unchanged, rejected.State);
        Assert.Empty(rejected.NewHistory);
        Assert.Empty(rejected.NewJobs);
    }

    private static ProcessGraph DepartmentApproval()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Demo");
        XNamespace bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
        var process = XDocument.Load(Path.Combine(folder, "department-approval.bpmn"))
            .Root!.Elements(bpmn + "process").Single();
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "department-approval.json")));
        var nodeSettings = settings.RootElement.GetProperty("nodeSettings");
        var transitionSettings = settings.RootElement.GetProperty("transitionSettings");

        var flows = process.Elements(bpmn + "sequenceFlow").Select(element =>
        {
            var id = Required(element, "id");
            JsonElement? condition = transitionSettings.TryGetProperty(id, out var config)
                ? config.GetProperty("condition").Clone()
                : null;
            return new Flow(id, Required(element, "sourceRef"), Required(element, "targetRef"), condition);
        }).ToArray();

        var nodes = process.Elements().Where(element => element.Name != bpmn + "sequenceFlow").Select(element =>
        {
            var id = Required(element, "id");
            return element.Name.LocalName switch
            {
                "startEvent" => new Node(id, NodeKind.Start),
                "endEvent" => new Node(id, NodeKind.End),
                "serviceTask" => new Node(id, NodeKind.ServiceTask, ActionKey: RequiredSetting(id, "actionKey")),
                "userTask" => new Node(id, NodeKind.UserTask, AssigneeId: RequiredSetting(id, "assigneeId")),
                "exclusiveGateway" => new Node(id, NodeKind.ExclusiveGateway, DefaultFlowId: Required(element, "default")),
                "parallelGateway" => new Node(id, flows.Count(flow => flow.FromNodeId == id) > 1
                    ? NodeKind.ParallelSplit : NodeKind.ParallelJoin),
                _ => throw new InvalidDataException($"Unsupported demo element: {element.Name}.")
            };
        }).ToArray();

        return new(nodes.Single(node => node.Kind == NodeKind.Start).Id,
            nodes.ToDictionary(node => node.Id, StringComparer.Ordinal),
            flows.ToDictionary(flow => flow.Id, StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [nodes.Single(node => node.Kind == NodeKind.ParallelSplit).Id] =
                    nodes.Single(node => node.Kind == NodeKind.ParallelJoin).Id
            });

        string RequiredSetting(string id, string name) =>
            nodeSettings.GetProperty(id).GetProperty(name).GetString()!;
        static string Required(XElement element, string name) =>
            (string?)element.Attribute(name) ?? throw new InvalidDataException($"Missing {name} on {element.Name}.");
    }

    private static ProcessGraph ParallelWith(bool secondIsUserTask) => MakeGraph(
        [new("Start", NodeKind.Start), new("Split", NodeKind.ParallelSplit),
            new("ZJob", NodeKind.ServiceTask, ActionKey: "validate-request"),
            secondIsUserTask ? new("AJob", NodeKind.UserTask, AssigneeId: "secretary")
                : new("AJob", NodeKind.ServiceTask, ActionKey: "validate-request"),
            new("Join", NodeKind.ParallelJoin), new("End", NodeKind.End)],
        [new("StartSplit", "Start", "Split"), new("Branch1", "Split", "ZJob"), new("Branch2", "Split", "AJob"),
            new("ZDone", "ZJob", "Join"), new("ADone", "AJob", "Join"), new("JoinEnd", "Join", "End")],
        new Dictionary<string, string> { ["Split"] = "Join" });

    private static ProcessGraph MakeGraph(Node[] nodes, Flow[] flows, IReadOnlyDictionary<string, string>? joins = null)
        => new("Start", nodes.ToDictionary(n => n.Id, StringComparer.Ordinal),
            flows.ToDictionary(f => f.Id, StringComparer.Ordinal), joins ?? new Dictionary<string, string>());

    private static JsonElement Json(string source)
    {
        using var document = JsonDocument.Parse(source);
        return document.RootElement.Clone();
    }
}
