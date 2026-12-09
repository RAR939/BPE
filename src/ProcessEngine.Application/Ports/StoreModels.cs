using System.Text.Json;
using ProcessEngine.Core.Definitions;
using ProcessEngine.Core.Execution;

namespace ProcessEngine.Application.Ports;

public sealed record DefinitionVersion(string Key, int Version, string Name, string BpmnXml, JsonElement NodeSettings, JsonElement TransitionSettings, ProcessGraph Graph, DateTimeOffset PublishedAt);
public sealed record InstanceRecord(string Id, string DefinitionKey, int Version, long Revision, ExecutionState State, IReadOnlyList<TransitionRecord> History, IReadOnlyList<WorkItem> Work, string CreatedBy);
public sealed record WorkItem(string Id, string Kind, string Status, JsonElement Payload, int Attempts, DateTimeOffset NextAttemptAt, DateTimeOffset? LeaseUntil = null, Guid? LeaseId = null, string? LastError = null);
public sealed record CommandKey(string ActorId, Guid CommandId);
public sealed record CommandReceipt(CommandKey Key, string Fingerprint, int HttpStatus, string BodyJson);
public enum CommitKind { Applied, Conflict, Duplicate }
public sealed record CommitResult(CommitKind Kind, long? Revision = null, CommandReceipt? Receipt = null);
public sealed record WorkLease(string InstanceId, WorkItem WorkItem, long Revision);
