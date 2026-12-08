using System.Text.Json;

namespace ProcessEngine.Core.Execution;

public sealed record EngineCommand(
    CommandKind Kind,
    DateTimeOffset At,
    string ActorId,
    string? TaskId = null,
    string? JobId = null,
    JsonElement? Result = null,
    string? ErrorCode = null);

public sealed record EngineResult(
    ExecutionState State,
    IReadOnlyList<TransitionRecord> NewHistory,
    IReadOnlyList<ServiceTaskJob> NewJobs,
    string? ErrorCode = null);
