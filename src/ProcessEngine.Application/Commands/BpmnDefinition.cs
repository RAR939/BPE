using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using ProcessEngine.Application.Ports;
using ProcessEngine.Core.Definitions;

namespace ProcessEngine.Application.Commands;

internal static class BpmnDefinition
{
    private static readonly XNamespace Bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";

    private static readonly XNamespace Diagram = "http://www.omg.org/spec/BPMN/20100524/DI";

    public static DefinitionVersion Parse(string key, string xml, JsonElement nodesJson, JsonElement flowsJson,
        DateTimeOffset now)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 8_000_000
            });
            var root = XDocument.Load(reader).Root;
            var processes = root?.Elements(Bpmn + "process").ToArray();
            if (root?.Name != Bpmn + "definitions" || processes is not { Length: 1 })
                throw Error("expected_process", "Expected one BPMN process.");
            foreach (var element in root.Elements())
                if (element.Name != Bpmn + "process" && element.Name != Diagram + "BPMNDiagram" &&
                    element.Name != Bpmn + "documentation")
                    throw Error("unsupported_element", $"Unsupported BPMN element {element.Name}.", (string?)element.Attribute("id"));
            var process = processes[0];
            var elements = process.Elements().Where(e => e.Name != Bpmn + "documentation").ToArray();
            var flows = new Dictionary<string, Flow>(StringComparer.Ordinal);
            var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
            foreach (var e in elements.Where(e => e.Name == Bpmn + "sequenceFlow"))
            {
                var id = Required(e, "id");
                CheckChildren(e);
                if (!flows.TryAdd(id, new Flow(id, Required(e, "sourceRef"), Required(e, "targetRef"),
                    Setting(flowsJson, id, "condition"))))
                    throw Error("duplicate_id", "Duplicate sequence flow ID.", id);
            }
            var incoming = flows.Values.ToLookup(f => f.ToNodeId, StringComparer.Ordinal);
            var outgoing = flows.Values.ToLookup(f => f.FromNodeId, StringComparer.Ordinal);
            foreach (var e in elements.Where(e => e.Name != Bpmn + "sequenceFlow"))
            {
                var id = Required(e, "id");
                CheckChildren(e);
                var kind = e.Name.Namespace == Bpmn ? e.Name.LocalName switch
                {
                    "startEvent" => NodeKind.Start,
                    "endEvent" => NodeKind.End,
                    "userTask" => NodeKind.UserTask,
                    "serviceTask" => NodeKind.ServiceTask,
                    "exclusiveGateway" => NodeKind.ExclusiveGateway,
                    "parallelGateway" when incoming[id].Count() == 1 => NodeKind.ParallelSplit,
                    "parallelGateway" when outgoing[id].Count() == 1 => NodeKind.ParallelJoin,
                    _ => throw Error("unsupported_element", $"Unsupported BPMN element {e.Name.LocalName}.", id)
                } : throw Error("unsupported_element", $"Unsupported BPMN element {e.Name}.", id);
                if (flows.ContainsKey(id) || !nodes.TryAdd(id, new Node(id, kind,
                    StringSetting(nodesJson, id, "assigneeId"), StringSetting(nodesJson, id, "actionKey"),
                    (string?)e.Attribute("default"))))
                    throw Error("duplicate_id", "Duplicate BPMN ID.", id);
            }
            foreach (var property in nodesJson.EnumerateObject())
            {
                if (!nodes.TryGetValue(property.Name, out var node) || property.Value.ValueKind != JsonValueKind.Object)
                    throw Error("invalid_node_settings", "Expected settings for an existing node.", property.Name);
                PayloadRules.ValidateSettings(node, property.Value);
            }
            foreach (var property in flowsJson.EnumerateObject())
                if (!flows.ContainsKey(property.Name) || property.Value.ValueKind != JsonValueKind.Object)
                    throw Error("invalid_transition_settings", "Expected settings for an existing flow.", property.Name);

            var joins = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var split in nodes.Values.Where(n => n.Kind == NodeKind.ParallelSplit))
            {
                var queue = new Queue<string>(outgoing[split.Id].Select(f => f.ToNodeId));
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var candidates = new HashSet<string>(StringComparer.Ordinal);
                while (queue.TryDequeue(out var target))
                {
                    if (!seen.Add(target) || !nodes.TryGetValue(target, out var node))
                        continue;
                    if (node.Kind == NodeKind.ParallelJoin)
                        candidates.Add(target);
                    else
                        foreach (var flow in outgoing[target])
                            queue.Enqueue(flow.ToNodeId);
                }
                if (candidates.Count != 1)
                    throw Error("invalid_parallel_block", "Expected one join for the split.", split.Id);
                joins.Add(split.Id, candidates.Single());
            }
            var starts = nodes.Values.Where(n => n.Kind == NodeKind.Start).ToArray();
            if (starts.Length != 1)
                throw Error("expected_start", "Expected one start event.");
            var graph = new ProcessGraph(starts[0].Id, nodes, flows, joins);
            var errors = new GraphValidator().Validate(graph);
            if (errors.Count != 0)
                throw new ProcessProblem(422, "invalid_definition", "Invalid BPMN graph.", errors);
            return new DefinitionVersion(key, 0, (string?)process.Attribute("name") ?? key, xml,
                nodesJson, flowsJson, graph, now);
        }
        catch (XmlException ex)
        {
            throw Error("invalid_xml", ex.Message);
        }
    }

    private static string Required(XElement e, string name) =>
        (string?)e.Attribute(name) ?? throw Error("missing_attribute", $"Missing {name}.", (string?)e.Attribute("id"));

    private static void CheckChildren(XElement e)
    {
        foreach (var child in e.Elements())
            if (child.Name != Bpmn + "documentation" && child.Name != Bpmn + "incoming" && child.Name != Bpmn + "outgoing")
                throw Error("unsupported_element", $"Unsupported BPMN element {child.Name}.", (string?)e.Attribute("id"));
    }

    private static JsonElement? Setting(JsonElement settings, string id, string field) =>
        settings.TryGetProperty(id, out var item) && item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(field, out var value) ? value : null;

    private static string? StringSetting(JsonElement settings, string id, string field)
    {
        var value = Setting(settings, id, field);
        if (value is null)
            return null;
        return value.Value.ValueKind == JsonValueKind.String ? value.Value.GetString()
            : throw Error("invalid_node_settings", $"Expected a string for {field}.", id);
    }

    private static ProcessProblem Error(string code, string message, string? id = null) =>
        new(422, "invalid_definition", "Invalid BPMN definition.", [new GraphError(code, message, id)]);
}
