using System.Text.Json;
using ProcessEngine.Core.Definitions;
using ProcessEngine.Core.Execution;
using Xunit;
using Engine = ProcessEngine.Core.Execution.ProcessEngine;

public sealed class EngineTests
{
    [Theory]
    [InlineData("a", "b")]
    [InlineData("b", "a")]
    public void Parallel_branches_complete_once(string first, string second)
    {
        var engine = new Engine();
        var graph = ParallelTasks();
        var start = engine.Apply(graph, Initial(), Command(CommandKind.Start));
        Assert.Null(start.ErrorCode);
        Assert.Equal(2, start.State.Tasks.Count);

        var one = engine.Apply(graph, start.State, Command(CommandKind.CompleteTask, "i:" + first));
        Assert.Equal(ProcessStatus.Running, one.State.Status);
        Assert.Contains(new Token("join", first == "a" ? "f4" : "f5", TokenState.WaitingJoin), one.State.Tokens);
        Assert.DoesNotContain(one.NewHistory, record => record.Kind == "Completed");

        var duplicate = engine.Apply(graph, one.State, Command(CommandKind.CompleteTask, "i:" + first));
        Assert.Equal("invalid_state", duplicate.ErrorCode);
        Assert.Same(one.State, duplicate.State);
        Assert.Empty(duplicate.NewHistory);
        Assert.Empty(duplicate.NewJobs);

        var two = engine.Apply(graph, one.State, Command(CommandKind.CompleteTask, "i:" + second));
        Assert.Equal(ProcessStatus.Completed, two.State.Status);
        Assert.Empty(two.State.Tokens);
        Assert.Single(two.NewHistory, record => record.FromNodeId == "join" && record.ToNodeId == "end");
        Assert.Single(two.NewHistory, record => record.Kind == "Completed");
        Assert.Equal("invalid_state", engine.Apply(graph, two.State, Command(CommandKind.CompleteTask, "i:" + second)).ErrorCode);
    }

    [Fact]
    public void Invalid_reference_leaves_the_snapshot_untouched()
    {
        var graph = ParallelTasks();
        var flows = graph.Flows.ToDictionary(pair => pair.Key, pair => pair.Value);
        flows["f1"] = flows["f1"] with { ToNodeId = "missing" };
        graph = graph with { Flows = flows };

        Assert.Contains(new GraphValidator().Validate(graph), error => error.Code == "invalid_reference");

        var original = Initial();
        var result = new Engine().Apply(graph, original, Command(CommandKind.Start));
        Assert.Equal("invalid_definition", result.ErrorCode);
        Assert.Same(original, result.State);
        Assert.Empty(result.NewHistory);
        Assert.Empty(result.NewJobs);
    }

    [Fact]
    public void Two_consecutive_splits_with_direct_flows_finish_during_start()
    {
        Node[] nodes =
        [
            new("start", NodeKind.Start),
            new("split1", NodeKind.ParallelSplit), new("join1", NodeKind.ParallelJoin),
            new("split2", NodeKind.ParallelSplit), new("join2", NodeKind.ParallelJoin),
            new("end", NodeKind.End)
        ];
        Flow[] flows =
        [
            new("begin", "start", "split1"), new("b1", "split1", "join1"), new("a1", "split1", "join1"),
            new("next", "join1", "split2"), new("b2", "split2", "join2"), new("a2", "split2", "join2"),
            new("finish", "join2", "end")
        ];
        var graph = Graph(nodes, flows, new Dictionary<string, string> { ["split1"] = "join1", ["split2"] = "join2" });

        var result = new Engine().Apply(graph, Initial(), Command(CommandKind.Start));

        Assert.Null(result.ErrorCode);
        Assert.Equal(ProcessStatus.Completed, result.State.Status);
        Assert.Equal("end", result.State.Outcome);
        Assert.Empty(result.State.Tokens);
        Assert.Single(result.NewHistory, record => record.Kind == "Completed");
        Assert.Equal(flows.Length, result.NewHistory.Count(record => record.Kind == "FlowTaken"));
    }

    private static ProcessGraph ParallelTasks()
    {
        Node[] nodes =
        [
            new("start", NodeKind.Start), new("split", NodeKind.ParallelSplit),
            new("a", NodeKind.UserTask, "a"), new("b", NodeKind.UserTask, "b"),
            new("join", NodeKind.ParallelJoin), new("end", NodeKind.End)
        ];
        Flow[] flows =
        [
            new("f1", "start", "split"), new("f2", "split", "a"), new("f3", "split", "b"),
            new("f4", "a", "join"), new("f5", "b", "join"), new("f6", "join", "end")
        ];
        return Graph(nodes, flows, new Dictionary<string, string> { ["split"] = "join" });
    }

    private static ProcessGraph Graph(Node[] nodes, Flow[] flows, Dictionary<string, string> joins) =>
        new("start", nodes.ToDictionary(node => node.Id), flows.ToDictionary(flow => flow.Id), joins);

    private static ExecutionState Initial() =>
        new("i", ProcessStatus.Running, JsonSerializer.SerializeToElement(new { }),
            new Dictionary<string, JsonElement>(), [], [], new Dictionary<string, JobResult>(), null, 0);

    private static EngineCommand Command(CommandKind kind, string? task = null) =>
        new(kind, DateTimeOffset.UnixEpoch, "user", TaskId: task, Result: JsonSerializer.SerializeToElement(new { }));
}
