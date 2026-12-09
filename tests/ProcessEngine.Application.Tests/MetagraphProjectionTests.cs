using System.Text.Json;
using ProcessEngine.Application.Metagraph;
using ProcessEngine.Core.Execution;
using Xunit;

namespace ProcessEngine.Application.Tests;

public sealed class MetagraphProjectionTests
{
    [Fact]
    public void Finds_tasks_from_the_request_and_open_tasks_across_requests()
    {
        var firstRequest = new ElementId(ElementKind.BusinessObject, "request-1", "department");
        var secondRequest = firstRequest with { Id = "request-2" };
        var first = MetagraphProjection.Project(firstRequest, "department-approval", 2, Snapshot("first", UserTaskStatus.Completed));
        var second = MetagraphProjection.Project(secondRequest, "department-approval", 2, Snapshot("second", UserTaskStatus.Cancelled));
        InstanceMetagraph[] graphs = [first, second];

        Assert.Equal(2, MetagraphProjection.TasksForObject(graphs, firstRequest).Count);
        Assert.Equal(new[] { "first:review", "second:review" },
            MetagraphProjection.OpenTasksForPerson(graphs, "supervisor").Select(task => task.Id.Id));
        Assert.Empty(MetagraphProjection.OpenTasksForPerson(graphs, "secretary"));
        Assert.Contains(new Relation(first.Instance, RelationKind.UsesDefinition,
            new(ElementKind.DefinitionVersion, "department-approval", "2")), first.Relations);

        var decision = Assert.Single(first.Elements, element => element.Id.Kind == ElementKind.Decision);
        Assert.True(decision.Data.GetProperty("result").GetProperty("approved").GetBoolean());
        Assert.Contains(new Relation(new(ElementKind.Task, "first:secretary", "first"),
            RelationKind.HasDecision, decision.Id), first.Relations);
        Assert.DoesNotContain(second.Elements, element => element.Id.Kind == ElementKind.Decision);
    }

    private static ExecutionState Snapshot(string instance, UserTaskStatus secretaryStatus) =>
        new(instance, ProcessStatus.Running, JsonSerializer.SerializeToElement(new { }),
            new Dictionary<string, JsonElement>(), [],
            [
                new(instance + ":secretary", instance, "secretary", "secretary", secretaryStatus,
                    secretaryStatus == UserTaskStatus.Completed ? JsonSerializer.SerializeToElement(new { approved = true }) : null),
                new(instance + ":review", instance, "review", "supervisor", UserTaskStatus.Open)
            ],
            new Dictionary<string, JobResult>(), null, 3);
}
