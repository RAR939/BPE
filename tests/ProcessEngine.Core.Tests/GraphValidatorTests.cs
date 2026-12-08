using System.Text.Json;
using ProcessEngine.Core.Definitions;
using Xunit;

namespace ProcessEngine.Core.Tests;

public sealed class GraphValidatorTests
{
    private static readonly GraphValidator Validator = new();

    [Theory]
    [InlineData("""{"field":"input.request.ready","operator":"eq","value":true}""")]
    [InlineData("""{"all":[{"field":"input.request.ready","operator":"eq","value":null},{"field":"results.job_1.count","operator":"eq","value":3}]}""")]
    public void ExclusiveAlternativesCanConvergeAtTheSameTask(string condition)
    {
        Assert.Empty(Validator.Validate(ChoiceGraph(condition)));
    }

    [Theory]
    [InlineData("""{"field":"input.ready","operator":"ne","value":true}""")]
    [InlineData("""{"field":"input..ready","operator":"eq","value":true}""")]
    [InlineData("""{"field":"results.job","operator":"eq","value":true}""")]
    [InlineData("""{"field":"input.ready","operator":"eq","value":[]}""")]
    [InlineData("""{"field":"input.ready","operator":"eq","value":{}}""")]
    [InlineData("""{"all":[]}""")]
    [InlineData("""{"all":[{"all":[{"field":"input.ready","operator":"eq","value":true}]}]}""")]
    public void InvalidConditionIsReportedOnItsFlow(string condition)
    {
        Assert.Contains(Validator.Validate(ChoiceGraph(condition)),
            error => error.Code == "invalid_condition" && error.ElementId == "accepted");
    }

    [Fact]
    public void BranchCannotBeEnteredFromOutsideItsSplit()
    {
        var graph = ParallelGraph();
        var nodes = new Dictionary<string, Node>(graph.Nodes)
        {
            ["choice"] = new("choice", NodeKind.ExclusiveGateway, DefaultFlowId: "bypass")
        };
        var flows = new Dictionary<string, Flow>(graph.Flows)
        {
            ["begin"] = new("begin", "start", "choice"),
            ["toSplit"] = new("toSplit", "choice", "split", Parse("""{"field":"input.fork","operator":"eq","value":true}""")),
            ["bypass"] = new("bypass", "choice", "a")
        };

        Assert.Contains(Validator.Validate(graph with { Nodes = nodes, Flows = flows }),
            error => error.Code == "invalid_branch_entry" && error.ElementId == "bypass");
    }

    [Fact]
    public void BranchCannotEndBeforeItsJoin()
    {
        var graph = ParallelGraph();
        var nodes = new Dictionary<string, Node>(graph.Nodes)
        {
            ["choice"] = new("choice", NodeKind.ExclusiveGateway, DefaultFlowId: "exit"),
            ["earlyEnd"] = new("earlyEnd", NodeKind.End)
        };
        var flows = new Dictionary<string, Flow>(graph.Flows)
        {
            ["branchA"] = new("branchA", "split", "choice"),
            ["toA"] = new("toA", "choice", "a", Parse("""{"field":"input.continue","operator":"eq","value":true}""")),
            ["exit"] = new("exit", "choice", "earlyEnd")
        };

        Assert.Contains(Validator.Validate(graph with { Nodes = nodes, Flows = flows }),
            error => error.Code == "invalid_branch" && error.ElementId == "earlyEnd");
    }

    [Fact]
    public void AFlowCannotReferenceAnIdWithDifferentCase()
    {
        var graph = ParallelGraph();
        var nodes = new Dictionary<string, Node>(graph.Nodes, StringComparer.OrdinalIgnoreCase);
        var flows = new Dictionary<string, Flow>(graph.Flows)
        {
            ["begin"] = new("begin", "start", "Split")
        };

        Assert.Contains(Validator.Validate(graph with { Nodes = nodes, Flows = flows }),
            error => error.Code == "invalid_reference" && error.ElementId == "begin");
    }

    [Fact]
    public void MissingStartOrEndpointsAreReported()
    {
        var graph = ParallelGraph();
        var flows = new Dictionary<string, Flow>(graph.Flows)
        {
            ["begin"] = new("begin", null!, null!)
        };

        var errors = Validator.Validate(graph with { StartNodeId = null!, Flows = flows });
        Assert.Contains(errors, error => error.Code == "invalid_start");
        Assert.Contains(errors, error => error.Code == "invalid_reference" && error.ElementId == "begin");
    }

    [Fact]
    public void AParallelSplitRequiresAJoinId()
    {
        var graph = ParallelGraph();
        var joins = new Dictionary<string, string> { ["split"] = null! };

        Assert.Contains(Validator.Validate(graph with { JoinBySplit = joins }),
            error => error.Code == "invalid_join" && error.ElementId == "split");
    }

    [Fact]
    public void ParallelBlocksCannotBeNested()
    {
        var graph = ParallelGraph();
        var nodes = new Dictionary<string, Node>(graph.Nodes)
        {
            ["innerSplit"] = new("innerSplit", NodeKind.ParallelSplit),
            ["innerJoin"] = new("innerJoin", NodeKind.ParallelJoin),
            ["c"] = new("c", NodeKind.UserTask, AssigneeId: "user")
        };
        var flows = new Dictionary<string, Flow>(graph.Flows)
        {
            ["branchA"] = new("branchA", "split", "innerSplit"),
            ["innerA"] = new("innerA", "innerSplit", "a"),
            ["innerC"] = new("innerC", "innerSplit", "c"),
            ["arriveA"] = new("arriveA", "a", "innerJoin"),
            ["arriveC"] = new("arriveC", "c", "innerJoin"),
            ["arriveInner"] = new("arriveInner", "innerJoin", "join")
        };
        var joins = new Dictionary<string, string>(graph.JoinBySplit) { ["innerSplit"] = "innerJoin" };

        Assert.Contains(Validator.Validate(graph with { Nodes = nodes, Flows = flows, JoinBySplit = joins }),
            error => error.Code == "invalid_branch" && error.ElementId == "innerSplit");
    }

    [Fact]
    public void TaskCycleIsRejectedEvenWhenTaskDegreesAreValid()
    {
        Node[] nodes =
        [
            new("start", NodeKind.Start),
            new("task", NodeKind.UserTask, AssigneeId: "user")
        ];
        Flow[] flows =
        [
            new("begin", "start", "task"),
            new("repeat", "task", "task")
        ];

        Assert.Contains(Validator.Validate(BuildGraph(nodes, flows)), error => error.Code == "cycle");
    }

    private static ProcessGraph ChoiceGraph(string condition)
    {
        Node[] nodes =
        [
            new("start", NodeKind.Start),
            new("choice", NodeKind.ExclusiveGateway, DefaultFlowId: "default"),
            new("task", NodeKind.UserTask, AssigneeId: "user"),
            new("end", NodeKind.End)
        ];
        Flow[] flows =
        [
            new("begin", "start", "choice"),
            new("accepted", "choice", "task", Parse(condition)),
            new("default", "choice", "task"),
            new("finish", "task", "end")
        ];
        return BuildGraph(nodes, flows);
    }

    private static ProcessGraph ParallelGraph()
    {
        Node[] nodes =
        [
            new("start", NodeKind.Start),
            new("split", NodeKind.ParallelSplit),
            new("a", NodeKind.UserTask, AssigneeId: "user"),
            new("b", NodeKind.UserTask, AssigneeId: "user"),
            new("join", NodeKind.ParallelJoin),
            new("end", NodeKind.End)
        ];
        Flow[] flows =
        [
            new("begin", "start", "split"),
            new("branchA", "split", "a"),
            new("branchB", "split", "b"),
            new("arriveA", "a", "join"),
            new("arriveB", "b", "join"),
            new("finish", "join", "end")
        ];
        return BuildGraph(nodes, flows, new Dictionary<string, string> { ["split"] = "join" });
    }

    private static ProcessGraph BuildGraph(
        IEnumerable<Node> nodes, IEnumerable<Flow> flows, IReadOnlyDictionary<string, string>? joinBySplit = null)
    {
        return new("start", nodes.ToDictionary(node => node.Id), flows.ToDictionary(flow => flow.Id),
            joinBySplit ?? new Dictionary<string, string>());
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
