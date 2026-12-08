using System.Text.Json;

namespace ProcessEngine.Core.Execution;

public enum ProcessStatus { Running, Paused, Completed, Cancelled, Failed }
public enum TokenState { WaitingTask, WaitingJob, WaitingJoin }
public enum UserTaskStatus { Open, Completed, Cancelled }
public enum CommandKind { Start, CompleteTask, CompleteJob, FailJob, Pause, Resume, Cancel }

public sealed record Token(string NodeId, string? ViaFlowId, TokenState State);

public sealed record UserTask(
    string Id,
    string InstanceId,
    string NodeId,
    string AssigneeId,
    UserTaskStatus Status,
    JsonElement? Result = null);

public sealed record JobResult(JsonElement? Result, string? ErrorCode, string? ActorId = null);

public sealed record ExecutionState(
    string InstanceId,
    ProcessStatus Status,
    JsonElement Input,
    IReadOnlyDictionary<string, JsonElement> Results,
    IReadOnlyList<Token> Tokens,
    IReadOnlyList<UserTask> Tasks,
    IReadOnlyDictionary<string, JobResult> JobResults,
    string? Outcome,
    long LastSequence);

public sealed record TransitionRecord(
    long Sequence,
    string Kind,
    DateTimeOffset At,
    string ActorId,
    string? NodeId,
    string? FromNodeId,
    string? ToNodeId,
    string? TaskId,
    ProcessStatus Status);

public sealed record ServiceTaskJob(
    string JobId,
    string InstanceId,
    string NodeId,
    string ActionKey,
    JsonElement Input,
    IReadOnlyDictionary<string, JsonElement> Results);
