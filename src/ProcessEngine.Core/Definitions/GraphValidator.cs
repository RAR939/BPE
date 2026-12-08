using System.Text.Json;
using System.Text.RegularExpressions;

namespace ProcessEngine.Core.Definitions;

public sealed class GraphValidator
{
    private static readonly Regex ElementId = new(@"\A[A-Za-z0-9_-]+\z", RegexOptions.CultureInvariant);

    public IReadOnlyList<GraphError> Validate(ProcessGraph graph)
    {
        var errors = new List<GraphError>();
        var nodes = graph.Nodes.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var flows = graph.Flows.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
        var outgoing = flows.Select(pair => pair.Value).ToLookup(flow => flow.FromNodeId, StringComparer.Ordinal);
        var incoming = flows.Select(pair => pair.Value).ToLookup(flow => flow.ToNodeId, StringComparer.Ordinal);

        if (graph.StartNodeId is null || !nodes.TryGetValue(graph.StartNodeId, out var start) ||
            start.Kind != NodeKind.Start || nodes.Values.Count(node => node.Kind == NodeKind.Start) != 1)
        {
            errors.Add(new("invalid_start", "The graph must have exactly one designated start."));
        }

        foreach (var (key, node) in nodes)
        {
            if (key != node.Id || !IsValidId(node.Id))
            {
                errors.Add(new("invalid_node_id", "Invalid node ID or dictionary key.", key));
            }

            ValidateNode(node, incoming[node.Id].Count(), outgoing[node.Id], errors);
        }

        foreach (var (key, flow) in flows)
        {
            if (key != flow.Id || !IsValidId(flow.Id))
            {
                errors.Add(new("invalid_flow_id", "Invalid flow ID or dictionary key.", key));
            }

            if (flow.FromNodeId is null || flow.ToNodeId is null ||
                !nodes.ContainsKey(flow.FromNodeId) || !nodes.ContainsKey(flow.ToNodeId))
            {
                errors.Add(new("invalid_reference", "Flow refers to a missing node.", key));
            }

            if (flow.Condition is { } condition && !IsValidCondition(condition))
            {
                errors.Add(new("invalid_condition", "Expected an eq condition or a nonempty all of eq conditions.", key));
            }
        }

        // Topology checks assume that all IDs and endpoints are usable.
        if (errors.Count != 0)
        {
            return errors;
        }

        ValidateTopology(graph.StartNodeId!, nodes, outgoing, incoming, errors);
        if (errors.Count == 0)
        {
            ValidateParallelBlocks(graph.JoinBySplit, nodes, outgoing, incoming, errors);
        }

        return errors;
    }

    private static void ValidateNode(
        Node node, int incoming, IEnumerable<Flow> outgoing, List<GraphError> errors)
    {
        var exits = outgoing.ToArray();
        var validDegree = node.Kind switch
        {
            NodeKind.Start => incoming == 0 && exits.Length == 1,
            NodeKind.End => incoming >= 1 && exits.Length == 0,
            NodeKind.UserTask or NodeKind.ServiceTask => incoming >= 1 && exits.Length == 1,
            NodeKind.ExclusiveGateway => incoming == 1 && exits.Length >= 2,
            NodeKind.ParallelSplit => incoming == 1 && exits.Length >= 2,
            NodeKind.ParallelJoin => incoming >= 2 && exits.Length == 1,
            _ => false
        };
        if (!validDegree)
        {
            errors.Add(new("invalid_degree", "Invalid number of incoming or outgoing flows.", node.Id));
        }

        if (node.Kind == NodeKind.ExclusiveGateway)
        {
            if (!exits.Any(flow => flow.Id == node.DefaultFlowId))
            {
                errors.Add(new("invalid_default", "Exclusive gateway requires a default outgoing flow.", node.Id));
            }

            foreach (var flow in exits.Where(flow => flow.Id != node.DefaultFlowId && !flow.Condition.HasValue))
            {
                errors.Add(new("missing_condition", "Non-default flow from an exclusive gateway requires a condition.", flow.Id));
            }
        }

        if (node.Kind == NodeKind.UserTask && string.IsNullOrWhiteSpace(node.AssigneeId))
        {
            errors.Add(new("missing_assignee", "User task requires an assignee.", node.Id));
        }

        if (node.Kind == NodeKind.ServiceTask && string.IsNullOrWhiteSpace(node.ActionKey))
        {
            errors.Add(new("missing_action", "Service task requires an action key.", node.Id));
        }
    }

    private static bool IsValidId(string? id) => id is not null && ElementId.IsMatch(id);

    private static bool IsValidCondition(JsonElement condition)
    {
        if (condition.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (condition.TryGetProperty("all", out var all))
        {
            return condition.EnumerateObject().Count() == 1 &&
                all.ValueKind == JsonValueKind.Array &&
                all.GetArrayLength() > 0 &&
                all.EnumerateArray().All(IsSimpleCondition);
        }

        return IsSimpleCondition(condition);
    }

    private static bool IsSimpleCondition(JsonElement condition)
    {
        return condition.ValueKind == JsonValueKind.Object &&
            condition.EnumerateObject().Count() == 3 &&
            condition.TryGetProperty("field", out var field) && field.ValueKind == JsonValueKind.String &&
            IsFieldPath(field.GetString()!) &&
            condition.TryGetProperty("operator", out var op) && op.ValueKind == JsonValueKind.String &&
            op.ValueEquals("eq") &&
            condition.TryGetProperty("value", out var value) &&
            value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or
                JsonValueKind.False or JsonValueKind.Null;
    }

    private static bool IsFieldPath(string path)
    {
        var parts = path.Split('.');
        return parts.All(part => part.Length > 0) &&
            ((parts.Length >= 2 && parts[0] == "input") ||
             (parts.Length >= 3 && parts[0] == "results" && IsValidId(parts[1])));
    }

    private static void ValidateTopology(
        string start,
        Dictionary<string, Node> nodes,
        ILookup<string, Flow> outgoing,
        ILookup<string, Flow> incoming,
        List<GraphError> errors)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(start);
        while (pending.TryPop(out var id))
        {
            if (reached.Add(id))
            {
                foreach (var flow in outgoing[id])
                {
                    pending.Push(flow.ToNodeId);
                }
            }
        }

        foreach (var id in nodes.Keys.Where(id => !reached.Contains(id)))
        {
            errors.Add(new("unreachable", "Node is unreachable from start.", id));
        }

        var indegree = nodes.Keys.ToDictionary(id => id, id => incoming[id].Count(), StringComparer.Ordinal);
        var ready = new Queue<string>(nodes.Keys.Where(id => indegree[id] == 0));
        var processed = 0;
        while (ready.TryDequeue(out var id))
        {
            processed++;
            foreach (var flow in outgoing[id])
            {
                if (--indegree[flow.ToNodeId] == 0)
                {
                    ready.Enqueue(flow.ToNodeId);
                }
            }
        }

        if (processed != nodes.Count)
        {
            errors.Add(new("cycle", "Cycles are not supported."));
        }
    }

    private static void ValidateParallelBlocks(
        IReadOnlyDictionary<string, string> joinBySplit,
        Dictionary<string, Node> nodes,
        ILookup<string, Flow> outgoing,
        ILookup<string, Flow> incoming,
        List<GraphError> errors)
    {
        var mappings = joinBySplit.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var splitsByJoin = mappings.ToLookup(pair => pair.Value, StringComparer.Ordinal);

        foreach (var splitId in mappings.Keys)
        {
            if (!nodes.TryGetValue(splitId, out var split) || split.Kind != NodeKind.ParallelSplit)
            {
                errors.Add(new("invalid_join", "Join mapping must start at a parallel split.", splitId));
            }
        }

        foreach (var node in nodes.Values)
        {
            if (node.Kind == NodeKind.ParallelJoin && splitsByJoin[node.Id].Count() != 1)
            {
                errors.Add(new("invalid_join", "Each join must belong to exactly one split.", node.Id));
            }

            if (node.Kind != NodeKind.ParallelSplit)
            {
                continue;
            }

            if (!mappings.TryGetValue(node.Id, out var joinId) || joinId is null ||
                !nodes.TryGetValue(joinId, out var join) || join.Kind != NodeKind.ParallelJoin)
            {
                errors.Add(new("invalid_join", "Parallel split requires a matching join.", node.Id));
                continue;
            }

            var occupied = new HashSet<string>(StringComparer.Ordinal);
            var arrivals = new HashSet<string>(StringComparer.Ordinal);
            foreach (var branch in outgoing[node.Id])
            {
                var (branchNodes, branchArrivals) = TraceBranch(branch, joinId, nodes, outgoing, incoming, errors);

                if (branchArrivals.Count != 1)
                {
                    errors.Add(new("invalid_branch", "Each branch must enter its join through exactly one flow.", branch.Id));
                }

                if (branchNodes.Overlaps(occupied) || branchArrivals.Overlaps(arrivals))
                {
                    errors.Add(new("overlapping_branches", "Parallel branches must remain separate until their join.", branch.Id));
                }

                occupied.UnionWith(branchNodes);
                arrivals.UnionWith(branchArrivals);
            }

            if (!arrivals.SetEquals(incoming[joinId].Select(flow => flow.Id)))
            {
                errors.Add(new("invalid_join", "Join has incoming flows outside its split.", joinId));
            }
        }
    }

    private static (HashSet<string> Nodes, HashSet<string> Arrivals) TraceBranch(
        Flow entry, string joinId, Dictionary<string, Node> nodes,
        ILookup<string, Flow> outgoing, ILookup<string, Flow> incoming, List<GraphError> errors)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var arrivals = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<Flow>();
        pending.Push(entry);
        while (pending.TryPop(out var flow))
        {
            var id = flow.ToNodeId;
            if (id == joinId)
            {
                arrivals.Add(flow.Id);
                continue;
            }

            if (!visited.Add(id))
            {
                continue;
            }

            if (nodes[id].Kind is NodeKind.End or NodeKind.ParallelSplit or NodeKind.ParallelJoin)
            {
                errors.Add(new("invalid_branch", "Branch must reach its join without an end or nested parallel gateway.", id));
                continue;
            }

            foreach (var next in outgoing[id])
            {
                pending.Push(next);
            }
        }

        // Entering a branch from another path could strand a token at its join.
        foreach (var id in visited)
        {
            foreach (var input in incoming[id])
            {
                if (input.Id != entry.Id && !visited.Contains(input.FromNodeId))
                {
                    errors.Add(new("invalid_branch_entry", "Incoming flow enters a parallel branch from outside.", input.Id));
                }
            }
        }

        return (visited, arrivals);
    }
}
