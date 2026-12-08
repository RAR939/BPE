using System.Text.Json;

namespace ProcessEngine.Core.Definitions;

public enum NodeKind { Start, End, UserTask, ServiceTask, ExclusiveGateway, ParallelSplit, ParallelJoin }

public sealed record Node(
    string Id,
    NodeKind Kind,
    string? AssigneeId = null,
    string? ActionKey = null,
    string? DefaultFlowId = null);

public sealed record Flow(string Id, string FromNodeId, string ToNodeId, JsonElement? Condition = null);

public sealed record ProcessGraph(
    string StartNodeId,
    IReadOnlyDictionary<string, Node> Nodes,
    IReadOnlyDictionary<string, Flow> Flows,
    IReadOnlyDictionary<string, string> JoinBySplit);

public sealed record GraphError(string Code, string Message, string? ElementId = null);
