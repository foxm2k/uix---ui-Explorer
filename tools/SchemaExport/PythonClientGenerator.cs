using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Uix.Tools.SchemaExport;

/// <summary>
/// Generates the typed part of the Python client (<c>python/src/uix/_generated/*.py</c>, SPEC-PHASE2 §9.3) directly from the
/// exported schema text (<c>protocol/schema/protocol.schema.json</c> and <c>methods.json</c>): frozen dataclasses with
/// <c>from_dict</c>/<c>to_dict</c> (camelCase on the wire, snake_case in Python), tolerant <c>StrEnum</c>s, one typed wrapper
/// per method and one exception class per error code. Deterministic; the header carries the SHA-256 of both schema files
/// (LF-normalised, the same hash as the TypeScript header), so a contract test can tell whether the files are current.
/// Unknown schema shapes fail loudly instead of producing loose types.
/// </summary>
public static class PythonClientGenerator
{
    public const string ProtocolFile = "python/src/uix/_generated/protocol.py";
    public const string MethodsFile = "python/src/uix/_generated/methods.py";
    public const string ErrorsFile = "python/src/uix/_generated/errors.py";
    public const string PackageFile = "python/src/uix/_generated/__init__.py";

    /// <summary>Per-call options every method wrapper takes; a params field with one of these names would clash.</summary>
    private static readonly string[] CallOptions = ["timeout", "cancel"];

    private static readonly HashSet<string> Keywords =
    [
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del", "elif",
        "else", "except", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda", "nonlocal", "not", "or",
        "pass", "raise", "return", "try", "while", "with", "yield",
    ];

    /// <summary>
    /// Error codes whose class gets a hand-written mixin from <c>uix._errors_base</c> (extra attributes) or another name.
    /// <c>Timeout</c> becomes <c>UixTimeoutError</c> so it never shadows Python's built-in <c>TimeoutError</c>.
    /// </summary>
    private static readonly Dictionary<string, (string ClassName, string? Mixin)> SpecialErrors = new(StringComparer.Ordinal)
    {
        ["SelectorSyntax"] = ("SelectorSyntaxError", "SelectorSyntaxDetails"),
        ["Timeout"] = ("UixTimeoutError", "TimeoutDetails"),

        // SPEC-PHASE4 §10: reason, count, waited_ms, … from ActionErrorData.
        ["ActionDenied"] = ("ActionDeniedError", "ActionErrorDetails"),
        ["NotActionable"] = ("NotActionableError", "ActionErrorDetails"),
        ["ActionFailed"] = ("ActionFailedError", "ActionErrorDetails"),
    };

    /// <summary>Hand-written helper methods appended to a generated dataclass (SPEC-PHASE2 §9.3).</summary>
    private static readonly Dictionary<string, string[]> Extensions = new(StringComparer.Ordinal)
    {
        ["ElementScreenshotResult"] =
        [
            "def png_bytes(self) -> bytes:",
            "    \"\"\"The PNG image (``data`` decoded from base64).\"\"\"",
            "    return base64.b64decode(self.data)",
        ],
        ["AnnotatedScreenshotResult"] = Lines(""""
            def png_bytes(self) -> bytes:
                """The PNG image with the marks (``data`` decoded from base64)."""
                return base64.b64decode(self.data)

            def legend(self) -> str:
                """One line per mark, ``42 → e:42 button "Speichern"`` (the same text as the CLI and the MCP tool)."""
                lines = [mark.legend_line() for mark in self.marks] or ["(no visible interactive elements to mark)"]
                if self.truncated:
                    lines.append("… more interactive elements than marks; raise max_marks or take a screenshot of a smaller element")
                return "\n".join(lines)
            """"),

        // The name escaped like Uix.Client.ScreenshotLegend: quotes, backslashes and control/line separators cannot break the line.
        ["ScreenshotMark"] = Lines(""""
            def legend_line(self) -> str:
                """``42 → e:42 button "Speichern"`` (tech prefix unless uia; the name escaped to one line)."""
                # Like the C# legend, per UTF-16 unit: only BMP characters have a category there (astral ones are surrogates).
                def category(c: str) -> str:
                    return unicodedata.category(c) if ord(c) < 0x10000 else "Co"

                def token(value: str) -> str:
                    # Roles/techs are open strings (CDP: tag names): nothing that could start a line, a quote or a fake mark.
                    breakers = ("Cc", "Cf", "Zs", "Zl", "Zp")
                    return "".join("_" if c in '"\\' or category(c) in breakers else c for c in value) or "_"

                role = token(self.role) if self.tech.lower() == "uia" else f"{token(self.tech)}:{token(self.role)}"
                if not self.name:
                    return f"{self.label} → {self.element_id} {role}"
                escapes = {'"': '\\"', "\\": "\\\\", "\n": "\\n", "\r": "\\r", "\t": "\\t"}
                hidden = ("Cc", "Cf", "Zl", "Zp")
                name = "".join(escapes.get(c) or (f"\\u{ord(c):04x}" if category(c) in hidden else c) for c in self.name)
                return f'{self.label} → {self.element_id} {role} "{name}"'
            """"),

        // Invariant 19: the typed text never shows up in a repr (tracebacks, logs, debuggers) – only its length.
        ["TypeParams"] =
        [
            "def __repr__(self) -> str:",
            "    \"\"\"Like the dataclass repr, but the text redacted to its length (invariant 19).\"\"\"",
            "    fields = \", \".join(f\"{name}={getattr(self, name)!r}\" for name in self.__dataclass_fields__ if name != \"text\")",
            "    length = len(self.text) if isinstance(self.text, str) else \"?\"",
            "    return f\"TypeParams(text=<redacted {length} chars>, {fields})\"",
        ],

        // S27: recorded text (steps in notifications, recorder.stop, code.export) never shows up in a repr either.
        ["RecordedStep"] =
        [
            "def __repr__(self) -> str:",
            "    \"\"\"Like the dataclass repr, but the text redacted to its length (invariant 19).\"\"\"",
            "    fields = \", \".join(f\"{name}={getattr(self, name)!r}\" for name in self.__dataclass_fields__ if name != \"text\")",
            "    length = len(self.text) if isinstance(self.text, str) else 0",
            "    return f\"RecordedStep(text=<redacted {length} chars>, {fields})\"",
        ],
    };

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');

    /// <summary>Hash of the schema files as written in the header of every generated file.</summary>
    public static string SchemaHash(string typesJson, string methodsJson) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(typesJson) + Normalize(methodsJson))));

    public static IReadOnlyList<(string Path, string Content)> Generate(string typesJson, string methodsJson)
    {
        var hash = SchemaHash(typesJson, methodsJson);
        var defs = JsonNode.Parse(Normalize(typesJson))!["$defs"]!.AsObject();
        var methods = JsonNode.Parse(Normalize(methodsJson))!.AsObject();
        var model = new SchemaModel(defs);
        return
        [
            (ProtocolFile, GenerateProtocol(model, hash)),
            (MethodsFile, GenerateMethods(model, methods, hash)),
            (ErrorsFile, GenerateErrors(methods, hash)),
            (PackageFile, GeneratePackage(hash)),
        ];
    }

    private static string Normalize(string text) => text.ReplaceLineEndings("\n");

    // ---------------------------------------------------------------- protocol.py

    private static string GenerateProtocol(SchemaModel model, string hash)
    {
        var w = new PyWriter();
        Header(w, hash, "Protocol types of the Uix daemon (SPEC §6, SPEC-PHASE2 §9.3).", [
            "",
            "Every protocol object is a frozen dataclass with snake_case fields; ``from_dict`` reads the camelCase wire form and",
            "ignores unknown fields, ``to_dict`` writes it and omits optional fields that are ``None``. String enums are",
            "``StrEnum``s; a value this client does not know yet (a newer daemon) stays a plain ``str`` (forward compatibility,",
            "SPEC-PHASE2 §2).",
        ]);
        w.Line("from __future__ import annotations");
        w.Line();
        w.Line("import base64");
        w.Line("import unicodedata");
        w.Line("from collections.abc import Mapping");
        w.Line("from dataclasses import dataclass");
        w.Line("from enum import StrEnum");
        w.Line("from typing import Any, TypeVar");
        w.Line();
        w.Line("__all__ = [");
        foreach (var name in model.Enums.Concat(model.Objects).Order(StringComparer.Ordinal))
        {
            w.Line($"    \"{name}\",");
        }

        w.Line("]");
        w.Line();
        w.Line("_E = TypeVar(\"_E\", bound=StrEnum)");
        w.Line();
        w.Line();
        w.Line("def _enum(enum_type: type[_E], value: str) -> _E | str:");
        w.Line("    \"\"\"The enum member for ``value``, or ``value`` itself if this client does not know it.\"\"\"");
        w.Line("    try:");
        w.Line("        return enum_type(value)");
        w.Line("    except ValueError:");
        w.Line("        return value");
        foreach (var name in model.Enums)
        {
            w.Line();
            w.Line();
            w.Line($"class {name}(StrEnum):");
            w.Line($"    \"\"\"Protocol enum ``{name}``.\"\"\"");
            w.Line();
            foreach (var value in model.EnumValues(name))
            {
                w.Line($"    {EnumMember(value)} = \"{value}\"");
            }
        }

        foreach (var name in model.Objects)
        {
            w.Line();
            w.Line();
            WriteDataclass(w, model, name);
        }

        return w.ToString();
    }

    private static void WriteDataclass(PyWriter w, SchemaModel model, string name)
    {
        var fields = model.Fields(name);
        w.Line("@dataclass(frozen=True, slots=True, kw_only=True)");
        w.Line($"class {name}:");
        w.Line($"    \"\"\"Protocol type ``{name}``.\"\"\"");
        w.Line();
        foreach (var field in fields.Where(f => f.Required))
        {
            w.Line($"    {field.PyName}: {field.Type.Annotation}");
        }

        foreach (var field in fields.Where(f => !f.Required))
        {
            w.Line($"    {field.PyName}: {field.Type.Annotation} | None = None");
        }

        if (fields.Count > 0)
        {
            w.Line();
        }

        w.Line("    @classmethod");
        w.Line($"    def from_dict(cls, data: Mapping[str, Any]) -> {name}:");
        w.Line($"        \"\"\"Reads the wire form; unknown fields are ignored.\"\"\"");
        if (fields.Count == 0)
        {
            w.Line("        return cls()");
        }
        else
        {
            w.Line("        return cls(");
            foreach (var field in fields)
            {
                var wire = $"data[\"{field.WireName}\"]";
                var value = field.Required
                    ? field.Type.Decode(wire)
                    : field.Type.IsIdentityDecode
                        ? $"data.get(\"{field.WireName}\")"
                        : $"None if data.get(\"{field.WireName}\") is None else {field.Type.Decode(wire)}";
                w.Line($"            {field.PyName}={value},");
            }

            w.Line("        )");
        }

        w.Line();
        w.Line("    def to_dict(self) -> dict[str, Any]:");
        w.Line("        \"\"\"The wire form (camelCase); optional fields that are ``None`` are left out.\"\"\"");
        if (fields.Count == 0)
        {
            w.Line("        return {}");
        }
        else
        {
            w.Line("        out: dict[str, Any] = {}");
            foreach (var field in fields)
            {
                var value = field.Type.Encode($"self.{field.PyName}");
                if (field.Required)
                {
                    w.Line($"        out[\"{field.WireName}\"] = {value}");
                }
                else
                {
                    w.Line($"        if self.{field.PyName} is not None:");
                    w.Line($"            out[\"{field.WireName}\"] = {value}");
                }
            }

            w.Line("        return out");
        }

        if (Extensions.TryGetValue(name, out var extension))
        {
            w.Line();
            foreach (var line in extension)
            {
                w.Line(line.Length == 0 ? "" : "    " + line);
            }
        }
    }

    // ---------------------------------------------------------------- methods.py

    private static string GenerateMethods(SchemaModel model, JsonObject methods, string hash)
    {
        var w = new PyWriter();
        Header(w, hash, "Protocol methods, notifications and error codes with one typed wrapper per method.", []);
        w.Line("from __future__ import annotations");
        w.Line();
        w.Line("import threading");
        w.Line("from collections.abc import Sequence");
        w.Line("from typing import Any, Final");
        w.Line();

        var methodList = methods["methods"]!.AsArray().Select(m => (
            Name: m!["name"]!.GetValue<string>(), Params: m["params"]!.GetValue<string>(), Result: m["result"]!.GetValue<string>())).ToList();
        var notifications = methods["notifications"]!.AsArray().Select(n => (
            Name: n!["name"]!.GetValue<string>(), Params: n["params"]!.GetValue<string>())).ToList();
        var imported = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (_, parameters, result) in methodList)
        {
            imported.Add(parameters);
            imported.Add(result);
            foreach (var field in model.Fields(parameters))
            {
                imported.UnionWith(field.Type.Names);
            }
        }

        imported.UnionWith(notifications.Select(n => n.Params));
        foreach (var name in imported)
        {
            if (!model.Objects.Contains(name) && !model.Enums.Contains(name))
            {
                throw new InvalidOperationException($"methods.json names '{name}', which is not in $defs.");
            }
        }

        w.Line("from .protocol import (");
        foreach (var name in imported)
        {
            w.Line($"    {name},");
        }

        w.Line(")");
        w.Line();
        w.Line("__all__ = [\"ERROR_CODES\", \"METHODS\", \"NOTIFICATIONS\", \"PROTOCOL_VERSION\", \"GeneratedMethods\"]");
        w.Line();
        w.Line("PROTOCOL_VERSION: Final = " + methods["protocolVersion"]!.GetValue<int>().ToString(CultureInfo.InvariantCulture));
        w.Line("\"\"\"Protocol version this client was generated for (``system.hello``).\"\"\"");
        w.Line();
        w.Line("METHODS: Final[dict[str, tuple[type[Any], type[Any]]]] = {");
        foreach (var (name, parameters, result) in methodList)
        {
            w.Line($"    \"{name}\": ({parameters}, {result}),");
        }

        w.Line("}");
        w.Line("\"\"\"Request methods: params and result type per method name.\"\"\"");
        w.Line();
        w.Line("NOTIFICATIONS: Final[dict[str, type[Any]]] = {");
        foreach (var (name, parameters) in notifications)
        {
            w.Line($"    \"{name}\": {parameters},");
        }

        w.Line("}");
        w.Line("\"\"\"Server-to-client notifications: params type per notification name.\"\"\"");
        w.Line();
        w.Line("ERROR_CODES: Final[dict[str, int]] = {");
        foreach (var (name, code) in methods["errorCodes"]!.AsObject())
        {
            w.Line($"    \"{name}\": {code!.GetValue<int>().ToString(CultureInfo.InvariantCulture)},");
        }

        w.Line("}");
        w.Line("\"\"\"JSON-RPC error codes of the daemon.\"\"\"");
        w.Line();
        w.Line();
        w.Line("class GeneratedMethods:");
        w.Line("    \"\"\"One typed method per protocol method. Every method also takes ``timeout`` (seconds) and ``cancel``");
        w.Line("    (a ``threading.Event``); see ``Client.call``.\"\"\"");
        w.Line();
        w.Line("    __slots__ = ()");
        w.Line();
        w.Line("    def _request(");
        w.Line("        self, method: str, params: dict[str, Any], timeout: float | None, cancel: threading.Event | None");
        w.Line("    ) -> Any:");
        w.Line("        raise NotImplementedError");
        foreach (var (name, parameters, result) in methodList)
        {
            w.Line();
            WriteMethod(w, model, name, parameters, result);
        }

        return w.ToString();
    }

    private static void WriteMethod(PyWriter w, SchemaModel model, string method, string parameters, string result)
    {
        var fields = model.Fields(parameters);
        foreach (var field in fields)
        {
            if (CallOptions.Contains(field.PyName))
            {
                throw new InvalidOperationException($"{parameters}.{field.WireName} clashes with the per-call option '{field.PyName}'.");
            }
        }

        w.Line($"    def {SnakeCase(method.Replace('.', '_'))}(");
        w.Line("        self,");
        foreach (var field in fields.Where(f => f.Required))
        {
            w.Line($"        {field.PyName}: {field.Type.ParameterAnnotation},");
        }

        w.Line("        *,");
        foreach (var field in fields.Where(f => !f.Required))
        {
            w.Line($"        {field.PyName}: {field.Type.ParameterAnnotation} | None = None,");
        }

        w.Line("        timeout: float | None = None,");
        w.Line("        cancel: threading.Event | None = None,");
        w.Line($"    ) -> {result}:");
        w.Line($"        \"\"\"``{method}``: ``{parameters}`` → ``{result}``.\"\"\"");
        if (fields.Count == 0)
        {
            w.Line($"        params = {parameters}()");
        }
        else
        {
            w.Line($"        params = {parameters}(");
            foreach (var field in fields)
            {
                var value = field.Type.IsArray
                    ? field.Required ? $"tuple({field.PyName})" : $"None if {field.PyName} is None else tuple({field.PyName})"
                    : field.PyName;
                w.Line($"            {field.PyName}={value},");
            }

            w.Line("        )");
        }

        w.Line($"        return {result}.from_dict(self._request(\"{method}\", params.to_dict(), timeout, cancel))");
    }

    // ---------------------------------------------------------------- errors.py

    private static string GenerateErrors(JsonObject methods, string hash)
    {
        var w = new PyWriter();
        Header(w, hash, "One exception class per daemon error code (SPEC-PHASE2 §9.4).", []);
        w.Line("from __future__ import annotations");
        w.Line();
        w.Line("from typing import Final");
        w.Line();
        var mixins = SpecialErrors.Values.Select(s => s.Mixin).OfType<string>().Append("UixError").Distinct().Order(StringComparer.Ordinal);
        w.Line($"from .._errors_base import {string.Join(", ", mixins)}");
        w.Line();
        var codes = methods["errorCodes"]!.AsObject().Select(p => (Name: p.Key, Code: p.Value!.GetValue<int>())).ToList();
        var classes = codes.Select(c => (c.Name, c.Code, Class: SpecialErrors.TryGetValue(c.Name, out var s) ? s.ClassName : c.Name + "Error",
            Mixin: SpecialErrors.TryGetValue(c.Name, out var m) ? m.Mixin : null)).ToList();
        w.Line("__all__ = [");
        foreach (var name in classes.Select(c => c.Class).Append("ERROR_CLASSES").Order(StringComparer.Ordinal))
        {
            w.Line($"    \"{name}\",");
        }

        w.Line("]");
        foreach (var (name, code, className, mixin) in classes)
        {
            w.Line();
            w.Line();
            w.Line($"class {className}({(mixin is null ? "" : mixin + ", ")}UixError):");
            w.Line($"    \"\"\"Daemon error ``{name}`` ({code.ToString(CultureInfo.InvariantCulture)}).\"\"\"");
            w.Line();
            w.Line($"    code_name = \"{name}\"");
            w.Line($"    code = {code.ToString(CultureInfo.InvariantCulture)}");
        }

        w.Line();
        w.Line();
        w.Line("ERROR_CLASSES: Final[dict[int, type[UixError]]] = {");
        foreach (var (_, code, className, _) in classes)
        {
            w.Line($"    {code.ToString(CultureInfo.InvariantCulture)}: {className},");
        }

        w.Line("}");
        w.Line("\"\"\"Exception class per error code; unknown codes raise ``UixError``.\"\"\"");
        return w.ToString();
    }

    private static string GeneratePackage(string hash)
    {
        var w = new PyWriter();
        Header(w, hash, "Code generated from the protocol schema: ``protocol``, ``methods`` and ``errors``.", []);
        return w.ToString();
    }

    // ---------------------------------------------------------------- helpers

    private static void Header(PyWriter w, string hash, string summary, IEnumerable<string> details)
    {
        w.Line("# Generated by tools/SchemaExport (PythonClientGenerator) from protocol/schema/*.json.");
        w.Line("# Do not edit by hand; run `dotnet run --project tools/SchemaExport` after changing a DTO in Uix.Protocol.");
        w.Line($"# schema-sha256: {hash}");
        var lines = details.ToList();
        if (lines.Count == 0)
        {
            w.Line($"\"\"\"{summary}\"\"\"");
        }
        else
        {
            w.Line($"\"\"\"{summary}");
            foreach (var line in lines)
            {
                w.Line(line);
            }

            w.Line("\"\"\"");
        }

        w.Line();
    }

    internal static string SnakeCase(string name)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                if (i > 0 && name[i - 1] != '_' && !char.IsUpper(name[i - 1]))
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static string FieldName(string wireName)
    {
        var name = SnakeCase(wireName);
        return Keywords.Contains(name) ? name + "_" : name;
    }

    private static string EnumMember(string value) => SnakeCase(value).ToUpperInvariant();

    /// <summary>The <c>$defs</c> split into enums and objects, with typed fields.</summary>
    private sealed class SchemaModel
    {
        private readonly JsonObject _defs;

        public SchemaModel(JsonObject defs)
        {
            _defs = defs;
            foreach (var (name, def) in defs)
            {
                if (def!["enum"] is JsonArray)
                {
                    Enums.Add(name);
                }
                else if (def["type"]?.GetValue<string>() == "object")
                {
                    Objects.Add(name);
                }
                else
                {
                    throw new InvalidOperationException($"$defs/{name} is neither an object nor a string enum.");
                }
            }
        }

        /// <summary>Enum names in <c>$defs</c> order (sorted by the exporter).</summary>
        public List<string> Enums { get; } = [];

        public List<string> Objects { get; } = [];

        public IEnumerable<string> EnumValues(string name) => _defs[name]!["enum"]!.AsArray().Select(v => v!.GetValue<string>());

        public List<PyField> Fields(string name)
        {
            var def = _defs[name] ?? throw new InvalidOperationException($"Unknown type '{name}'.");
            var required = def["required"]?.AsArray().Select(r => r!.GetValue<string>()).ToHashSet(StringComparer.Ordinal) ?? [];
            if (def["properties"] is not JsonObject properties)
            {
                return [];
            }

            return properties.Select(p => new PyField(p.Key, FieldName(p.Key), required.Contains(p.Key), TypeOf(p.Value!, $"{name}.{p.Key}"))).ToList();
        }

        /// <summary>Type of a property; <c>null</c> in a type list or <c>anyOf</c> only marks it nullable (optional fields).</summary>
        private PyType TypeOf(JsonNode node, string where)
        {
            if (node["$ref"] is JsonValue reference)
            {
                return Ref(reference.GetValue<string>(), where);
            }

            if (node["anyOf"] is JsonArray anyOf)
            {
                var options = anyOf.Where(o => o!["type"]?.GetValue<string>() != "null").ToList();
                if (options.Count != 1)
                {
                    throw new InvalidOperationException($"{where}: only 'type or null' unions are supported.");
                }

                return TypeOf(options[0]!, where);
            }

            var type = node["type"] switch
            {
                JsonArray types => types.Select(t => t!.GetValue<string>()).Where(t => t != "null").Single(),
                JsonValue single => single.GetValue<string>(),
                _ => throw new InvalidOperationException($"{where}: property without a type."),
            };
            return type switch
            {
                "string" => PyType.Primitive("str"),
                "integer" => PyType.Primitive("int"),
                "boolean" => PyType.Primitive("bool"),
                "number" => PyType.Float(),
                "array" => PyType.Array(TypeOf(node["items"] ?? throw new InvalidOperationException($"{where}: array without items."), where)),
                _ => throw new InvalidOperationException($"{where}: unsupported type '{type}'."),
            };
        }

        private PyType Ref(string reference, string where)
        {
            const string Prefix = "#/$defs/";
            if (!reference.StartsWith(Prefix, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"{where}: unsupported $ref '{reference}'.");
            }

            var name = reference[Prefix.Length..];
            return Enums.Contains(name) ? PyType.Enum(name)
                : Objects.Contains(name) ? PyType.Object(name)
                : throw new InvalidOperationException($"{where}: dangling $ref '{reference}'.");
        }
    }

    private sealed record PyField(string WireName, string PyName, bool Required, PyType Type);

    /// <summary>A Python field type with its decode (wire → Python) and encode (Python → wire) expressions.</summary>
    private sealed record PyType(
        string Annotation,
        string ParameterAnnotation,
        Func<string, string> Decode,
        Func<string, string> Encode,
        bool IsIdentityDecode,
        bool IsArray,
        IReadOnlyList<string> Names)
    {
        public static PyType Primitive(string name) => new(name, name, v => v, v => v, true, false, []);

        /// <summary>JSON numbers without a fraction arrive as <c>int</c>; the field is always a <c>float</c>.</summary>
        public static PyType Float() => new("float", "float", v => $"float({v})", v => v, false, false, []);

        /// <summary>A value this client does not know stays a <c>str</c> (SPEC-PHASE2 §2).</summary>
        public static PyType Enum(string name) =>
            new($"{name} | str", $"{name} | str", v => $"_enum({name}, {v})", v => $"str({v})", false, false, [name]);

        public static PyType Object(string name) => new(name, name, v => $"{name}.from_dict({v})", v => $"{v}.to_dict()", false, false, [name]);

        public static PyType Array(PyType item)
        {
            if (item.IsArray)
            {
                throw new InvalidOperationException("Nested arrays are not supported (flat DTOs, SPEC §6.2).");
            }

            var itemDecode = item.Decode("x");
            var itemEncode = item.Encode("x");
            return new(
                $"tuple[{item.Annotation}, ...]",
                $"Sequence[{item.ParameterAnnotation}]",
                v => item.IsIdentityDecode ? $"tuple({v})" : $"tuple({itemDecode} for x in {v})",
                v => itemEncode == "x" ? $"list({v})" : $"[{itemEncode} for x in {v}]",
                false,
                true,
                item.Names);
        }
    }

    /// <summary>Lines with LF endings.</summary>
    private sealed class PyWriter
    {
        private readonly StringBuilder _builder = new();

        public void Line(string text = "") => _builder.Append(text).Append('\n');

        public override string ToString() => _builder.ToString();
    }
}
