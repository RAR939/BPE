using System.Text.Json;
using ProcessEngine.Core.Execution;

namespace ProcessEngine.Application.Metagraph;

public enum ElementKind { BusinessObject, DefinitionVersion, Instance, Task, Person, Decision }
public enum RelationKind { HasInstance, UsesDefinition, ContainsTask, AssignedTo, HasDecision }

public sealed record ElementId(ElementKind Kind, string Id, string? Scope = null);
public sealed record Relation(ElementId From, RelationKind Kind, ElementId To);
public sealed record Element(ElementId Id, JsonElement Data);
public sealed record InstanceMetagraph(ElementId Instance, IReadOnlyList<Element> Elements, IReadOnlyList<Relation> Relations);

public static class MetagraphProjection
{
    // One instance forms a subgraph. Business objects and people can be shared across subgraphs.
    public static InstanceMetagraph Project(ElementId businessObject, string definitionKey, int version, ExecutionState state)
    {
        if (businessObject.Kind != ElementKind.BusinessObject || string.IsNullOrWhiteSpace(businessObject.Id))
            throw new ArgumentException("Expected a business object identifier.", nameof(businessObject));
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);

        var instance = new ElementId(ElementKind.Instance, state.InstanceId);
        var definition = new ElementId(ElementKind.DefinitionVersion, definitionKey,
            version.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var elements = new Dictionary<ElementId, Element>();
        var relations = new List<Relation>();

        void Add(ElementId id, object data) => elements.TryAdd(id, new(id, JsonSerializer.SerializeToElement(data)));
        void Link(ElementId from, RelationKind kind, ElementId to) => relations.Add(new(from, kind, to));

        Add(businessObject, new { });
        Add(definition, new { definitionKey, version });
        Add(instance, new { status = state.Status.ToString(), outcome = state.Outcome, sequence = state.LastSequence });
        Link(businessObject, RelationKind.HasInstance, instance);
        Link(instance, RelationKind.UsesDefinition, definition);

        foreach (var task in state.Tasks.OrderBy(task => task.Id, StringComparer.Ordinal))
        {
            var taskId = new ElementId(ElementKind.Task, task.Id, state.InstanceId);
            var person = new ElementId(ElementKind.Person, task.AssigneeId);
            Add(taskId, new { task.NodeId, status = task.Status.ToString() });
            Add(person, new { });
            Link(instance, RelationKind.ContainsTask, taskId);
            Link(taskId, RelationKind.AssignedTo, person);

            if (task.Status == UserTaskStatus.Completed && task.Result is { } result)
            {
                var decision = new ElementId(ElementKind.Decision, task.Id, state.InstanceId);
                Add(decision, new { result });
                Link(taskId, RelationKind.HasDecision, decision);
            }
        }

        return new(instance, Array.AsReadOnly(elements.Values.ToArray()), relations.AsReadOnly());
    }

    public static IReadOnlyList<Element> TasksForObject(IEnumerable<InstanceMetagraph> graphs, ElementId businessObject) =>
        graphs.Where(graph => graph.Relations.Contains(new(businessObject, RelationKind.HasInstance, graph.Instance)))
            .SelectMany(graph => graph.Elements.Where(element => element.Id.Kind == ElementKind.Task))
            .ToArray();

    public static IReadOnlyList<Element> OpenTasksForPerson(IEnumerable<InstanceMetagraph> graphs, string personId)
    {
        var person = new ElementId(ElementKind.Person, personId);
        return graphs.SelectMany(graph =>
        {
            var assigned = graph.Relations.Where(relation => relation.Kind == RelationKind.AssignedTo && relation.To == person)
                .Select(relation => relation.From).ToHashSet();
            return graph.Elements.Where(element => assigned.Contains(element.Id) &&
                element.Data.GetProperty("status").ValueEquals(nameof(UserTaskStatus.Open)));
        }).ToArray();
    }
}
