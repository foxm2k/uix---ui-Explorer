using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Uix.Protocol.Schema;
using Uix.Tools.SchemaExport;

namespace Uix.Protocol.Tests;

/// <summary>
/// S13 (AK-P2): the generated Python files (<c>python/src/uix/_generated/*.py</c>) are exactly what
/// <see cref="PythonClientGenerator"/> makes of the checked-in schema, and they carry its hash – the Python counterpart of
/// <see cref="SchemaExportContractTests.Generated_typescript_matches_the_schema"/>.
/// </summary>
public partial class PythonClientContractTests
{
    private const string Regenerate = "Run: dotnet run --project tools/SchemaExport";

    private static readonly string Root = FindRoot();

    [Fact]
    public void Generated_python_is_up_to_date()
    {
        var types = ReadNormalized(ProtocolSchema.TypesFile);
        var methods = ReadNormalized(ProtocolSchema.MethodsFile);
        var hash = PythonClientGenerator.SchemaHash(types, methods);
        var files = PythonClientGenerator.Generate(types, methods);
        Assert.Equal(
            [PythonClientGenerator.ProtocolFile, PythonClientGenerator.MethodsFile, PythonClientGenerator.ErrorsFile, PythonClientGenerator.PackageFile],
            files.Select(f => f.Path));
        foreach (var (path, content) in files)
        {
            var current = ReadNormalized(path);
            Assert.True(current == content, $"{path} is out of date or edited by hand. {Regenerate}");
            Assert.Equal(hash, HashLine().Match(current).Groups[1].Value);
        }

        // Same hash as the TypeScript header: both are generated from the same schema state.
        var ts = ReadNormalized("src/inspector-web/src/generated/protocol.ts");
        Assert.Contains($"// schema-sha256: {hash}", ts);
    }

    [Fact]
    public void Every_type_method_and_error_code_is_generated()
    {
        var (protocol, methods, errors) = Generated();
        foreach (var method in ProtocolMethods.Methods)
        {
            var name = PythonClientGenerator.SnakeCase(method.Name.Replace('.', '_'));
            Assert.Contains($"    def {name}(", methods);
            Assert.Contains($"return {method.ResultType.Name}.from_dict(self._request(\"{method.Name}\", params.to_dict(), timeout, cancel))", methods);
            Assert.Contains($"class {method.ParamsType.Name}:", protocol);
        }

        foreach (var (name, code) in ProtocolMethods.ErrorCodes)
        {
            var className = name == "Timeout" ? "UixTimeoutError" : name + "Error";
            Assert.Contains($"class {className}(", errors);
            Assert.Contains($"    {code}: {className},", errors);
        }

        Assert.DoesNotContain("class TimeoutError", errors); // never shadows the built-in
        Assert.Contains("class FilterOp(StrEnum):", protocol);
        Assert.Contains("    FUZZY = \"fuzzy\"", protocol);
        Assert.Contains("    op: FilterOp | str", protocol); // unknown enum values stay strings
        Assert.Contains("    class_: str | None = None", protocol); // keyword field
        Assert.Contains("            out[\"class\"] = self.class_", protocol);
        Assert.Contains("@dataclass(frozen=True, slots=True, kw_only=True)", protocol);
        Assert.Contains("    def png_bytes(self) -> bytes:", protocol);
    }

    [Theory]
    [InlineData("elementId", "element_id")]
    [InlineData("maxDimension", "max_dimension")]
    [InlineData("element_fromPoint", "element_from_point")]
    [InlineData("rightOf", "right_of")]
    [InlineData("aid", "aid")]
    public void Snake_case(string input, string expected) => Assert.Equal(expected, PythonClientGenerator.SnakeCase(input));

    [Fact]
    public void Unsupported_schema_shapes_fail_loudly()
    {
        var methods = ReadNormalized(ProtocolSchema.MethodsFile);
        var types = JsonNode.Parse(ReadNormalized(ProtocolSchema.TypesFile))!;

        var union = types.DeepClone();
        union["$defs"]!["Rect"]!["properties"]!["x"] = JsonNode.Parse("""{ "anyOf": [{ "type": "integer" }, { "type": "string" }] }""");
        Assert.Throws<InvalidOperationException>(() => PythonClientGenerator.Generate(union.ToJsonString(), methods));

        var nested = types.DeepClone();
        nested["$defs"]!["Rect"]!["properties"]!["x"] = JsonNode.Parse("""{ "type": "array", "items": { "type": "array", "items": { "type": "integer" } } }""");
        Assert.Throws<InvalidOperationException>(() => PythonClientGenerator.Generate(nested.ToJsonString(), methods));

        var clash = types.DeepClone();
        clash["$defs"]!["SelectorParseParams"]!["properties"]!["timeout"] = JsonNode.Parse("""{ "type": "integer" }""");
        var error = Assert.Throws<InvalidOperationException>(() => PythonClientGenerator.Generate(clash.ToJsonString(), methods));
        Assert.Contains("per-call option", error.Message);

        var dangling = types.DeepClone();
        dangling["$defs"]!["Rect"]!["properties"]!["x"] = JsonNode.Parse("""{ "$ref": "#/$defs/Missing" }""");
        Assert.Throws<InvalidOperationException>(() => PythonClientGenerator.Generate(dangling.ToJsonString(), methods));
    }

    [Fact]
    public void Generation_is_deterministic_and_line_ending_independent()
    {
        var types = ReadNormalized(ProtocolSchema.TypesFile);
        var methods = ReadNormalized(ProtocolSchema.MethodsFile);
        var first = PythonClientGenerator.Generate(types, methods);
        var crlf = PythonClientGenerator.Generate(types.Replace("\n", "\r\n"), methods.Replace("\n", "\r\n"));
        Assert.Equal(first, crlf);
        Assert.All(first, f => Assert.DoesNotContain("\r", f.Content));
    }

    private static (string Protocol, string Methods, string Errors) Generated()
    {
        var files = PythonClientGenerator.Generate(ReadNormalized(ProtocolSchema.TypesFile), ReadNormalized(ProtocolSchema.MethodsFile));
        return (files[0].Content, files[1].Content, files[2].Content);
    }

    private static string ReadNormalized(string relative) =>
        File.ReadAllText(Path.Combine(Root, relative)).ReplaceLineEndings("\n");

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Uix.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (Uix.slnx) not found.");
    }

    [GeneratedRegex(@"^# schema-sha256: ([0-9a-f]{64})$", RegexOptions.Multiline)]
    private static partial Regex HashLine();
}
