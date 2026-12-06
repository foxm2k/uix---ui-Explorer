using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;

namespace Uix.Protocol.Schema;

/// <summary>
/// Builds the JSON Schema of the protocol from the DTOs with <see cref="JsonSchemaExporter"/> and <see cref="UixJson.Options"/>,
/// so the schema describes exactly the wire format (ARCHITECTURE §5). Every DTO and enum becomes a named entry in
/// <c>$defs</c>; nested uses are <c>$ref</c>s. The output is deterministic (sorted, LF, fixed indentation).
/// </summary>
public static class ProtocolSchema
{
    /// <summary>Relative path (from the repository root) of the exported type schema.</summary>
    public const string TypesFile = "protocol/schema/protocol.schema.json";

    /// <summary>Relative path (from the repository root) of the exported method list.</summary>
    public const string MethodsFile = "protocol/schema/methods.json";

    /// <summary>Relative path of the bridge schema (types, requests and notifications of the extension bridge, SPEC-PHASE6 §2).</summary>
    public const string BridgeFile = "protocol/schema/bridge.schema.json";

    private const string DtoNamespace = "Uix.Protocol.Dtos";

    private const string BridgeNamespace = "Uix.Protocol.Bridge";

    private static readonly JsonSerializerOptions FileFormat = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The type schema: <c>$defs</c> with one entry per DTO/enum, sorted by name.</summary>
    public static JsonObject BuildTypes()
    {
        var defsNode = BuildDefs(RootTypes(), DtoNamespace);
        return new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$id"] = $"urn:uix:protocol:v{ProtocolInfo.Version}",
            ["title"] = $"Uix protocol v{ProtocolInfo.Version}",
            ["$defs"] = defsNode,
        };
    }

    /// <summary>
    /// The internal bridge between daemon and extension (SPEC-PHASE6 §2): its own version, <c>$defs</c> of the bridge DTOs, and the
    /// requests and notifications with their type names. Not part of the client protocol.
    /// </summary>
    public static JsonObject BuildBridge()
    {
        var requests = new JsonArray();
        foreach (var method in Bridge.BridgeProtocol.Requests)
        {
            requests.Add(new JsonObject { ["name"] = method.Name, ["params"] = method.ParamsType.Name, ["result"] = method.ResultType.Name });
        }

        var notifications = new JsonArray();
        foreach (var notification in Bridge.BridgeProtocol.Notifications)
        {
            notifications.Add(new JsonObject { ["name"] = notification.Name, ["params"] = notification.ParamsType.Name });
        }

        var errorCodes = new JsonObject();
        foreach (var field in typeof(Bridge.BridgeErrorCodes).GetFields().Where(f => f.IsLiteral).OrderBy(f => f.MetadataToken))
        {
            errorCodes[field.Name] = (int)field.GetRawConstantValue()!;
        }

        var roots = Bridge.BridgeProtocol.Requests.SelectMany(m => new[] { m.ParamsType, m.ResultType })
            .Concat(Bridge.BridgeProtocol.Notifications.Select(n => n.ParamsType));
        return new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$id"] = $"urn:uix:bridge:v{Bridge.BridgeInfo.Version}",
            ["title"] = $"Uix extension bridge v{Bridge.BridgeInfo.Version}",
            ["bridgeVersion"] = Bridge.BridgeInfo.Version,
            ["requests"] = requests,
            ["notifications"] = notifications,
            ["errorCodes"] = errorCodes,
            ["$defs"] = BuildDefs(roots, BridgeNamespace),
        };
    }

    private static JsonObject BuildDefs(IEnumerable<Type> rootTypes, string ns)
    {
        var defs = new SortedDictionary<string, JsonNode>(StringComparer.Ordinal);
        var pending = new Queue<Type>(rootTypes);
        var seen = new HashSet<Type>();
        while (pending.TryDequeue(out var type))
        {
            if (!seen.Add(type))
            {
                continue;
            }

            var schema = Export(type, nested => pending.Enqueue(nested), ns);
            var entry = new JsonObject { ["title"] = type.Name };
            foreach (var (key, value) in schema.AsObject())
            {
                entry[key] = value?.DeepClone();
            }

            if (!defs.TryAdd(type.Name, entry))
            {
                throw new InvalidOperationException($"Two protocol types are named '{type.Name}'.");
            }
        }

        var defsNode = new JsonObject();
        foreach (var (name, schema) in defs)
        {
            defsNode[name] = schema;
        }

        return defsNode;
    }

    /// <summary>Methods, notifications and error codes with the names of their <c>$defs</c> types.</summary>
    public static JsonObject BuildMethods()
    {
        var methods = new JsonArray();
        foreach (var method in ProtocolMethods.Methods)
        {
            methods.Add(new JsonObject
            {
                ["name"] = method.Name,
                ["params"] = method.ParamsType.Name,
                ["result"] = method.ResultType.Name,
            });
        }

        var notifications = new JsonArray();
        foreach (var notification in ProtocolMethods.Notifications)
        {
            notifications.Add(new JsonObject { ["name"] = notification.Name, ["params"] = notification.ParamsType.Name });
        }

        var errorCodes = new JsonObject();
        foreach (var (name, code) in ProtocolMethods.ErrorCodes)
        {
            errorCodes[name] = code;
        }

        return new JsonObject
        {
            ["protocolVersion"] = ProtocolInfo.Version,
            ["methods"] = methods,
            ["notifications"] = notifications,
            ["errorCodes"] = errorCodes,
        };
    }

    /// <summary>File content (indented, LF, trailing newline) of a schema document.</summary>
    public static string Format(JsonNode document) => document.ToJsonString(FileFormat) + "\n";

    /// <summary>
    /// Self-contained schema of one parameter object, e.g. for an MCP tool <c>inputSchema</c> (SPEC §7.2). Same exporter
    /// and options as <see cref="BuildTypes"/>; every nested DTO/enum (<c>$ref: #/$defs/X</c> in the type schema) is
    /// inlined, so the result needs no <c>$defs</c>. The root may be a DTO outside <c>Uix.Protocol.Dtos</c> (e.g. an
    /// MCP-only parameter object), as long as it is a JSON object.
    /// </summary>
    public static JsonObject BuildInputSchema(Type parameterType)
    {
        ArgumentNullException.ThrowIfNull(parameterType);
        var defs = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        var pending = new Queue<Type>();
        var root = Export(parameterType, pending.Enqueue, DtoNamespace);
        while (pending.TryDequeue(out var nested))
        {
            if (!defs.ContainsKey(nested.Name))
            {
                defs[nested.Name] = Export(nested, pending.Enqueue, DtoNamespace);
            }
        }

        if (root is not JsonObject rootObject || rootObject["type"]?.GetValue<string>() != "object")
        {
            throw new InvalidOperationException($"{parameterType.Name} is not exported as a JSON object.");
        }

        return (JsonObject)Inline(rootObject, defs, depth: 0);
    }

    private static JsonNode Inline(JsonNode node, IReadOnlyDictionary<string, JsonNode> defs, int depth)
    {
        if (depth > 32)
        {
            throw new InvalidOperationException("Protocol types are nested too deeply (recursive DTO?).");
        }

        switch (node)
        {
            case JsonObject obj when obj["$ref"] is JsonValue reference:
                var name = reference.GetValue<string>()["#/$defs/".Length..];
                return Inline(defs[name], defs, depth + 1);
            case JsonObject obj:
                var copy = new JsonObject();
                foreach (var (key, value) in obj)
                {
                    copy[key] = value is null ? null : Inline(value, defs, depth);
                }

                return copy;
            case JsonArray array:
                return new JsonArray(array.Select(item => item is null ? null : Inline(item, defs, depth)).ToArray());
            default:
                return node.DeepClone();
        }
    }

    private static IEnumerable<Type> RootTypes() =>
        ProtocolMethods.Methods.SelectMany(m => new[] { m.ParamsType, m.ResultType })
            .Concat(ProtocolMethods.Notifications.Select(n => n.ParamsType))
            .Concat(ProtocolMethods.ExtraTypes);

    private static JsonNode Export(Type type, Action<Type> onNested, string ns)
    {
        var options = new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) =>
            {
                var nodeType = Nullable.GetUnderlyingType(context.TypeInfo.Type) ?? context.TypeInfo.Type;
                if (context.Path.IsEmpty || nodeType.Namespace != ns)
                {
                    return node;
                }

                // Nested DTO/enum: reference the shared definition. The exporter's own "$ref"s to earlier
                // occurrences of the same type only ever sit inside nodes replaced here, so none survive.
                onNested(nodeType);
                var reference = new JsonObject { ["$ref"] = $"#/$defs/{nodeType.Name}" };
                return AllowsNull(node)
                    ? new JsonObject { ["anyOf"] = new JsonArray(reference, new JsonObject { ["type"] = "null" }) }
                    : reference;
            },
        };
        var schema = JsonSchemaExporter.GetJsonSchemaAsNode(UixJson.Options, type, options);
        if (schema.ToJsonString().Contains("\"#/properties", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Schema of {type.Name} still contains a positional $ref.");
        }

        return schema;
    }

    private static bool AllowsNull(JsonNode node)
    {
        if (node is not JsonObject obj)
        {
            return false;
        }

        if (obj["type"] is JsonArray types && types.Any(t => t?.GetValue<string>() == "null"))
        {
            return true;
        }

        return obj["enum"] is JsonArray values && values.Any(v => v is null);
    }
}
