using System.Diagnostics;
using Uix.Protocol.Schema;
using Uix.Tools.SchemaExport;

// Exports the protocol schema (protocol/schema/*.json), regenerates the Python client types (python/src/uix/_generated/*.py,
// PythonClientGenerator, no external tools) and the TypeScript types (src/inspector-web/src/generated/protocol.ts) via
// json-schema-to-typescript, and the bridge types of the extension (src/browser-extension/src/generated/bridge.ts). Deterministic: running it twice changes nothing.
// Usage: dotnet run --project tools/SchemaExport [-- --check] [-- --no-ts]
//   --check   only compare, write nothing; exit 1 if any output is out of date
//   --no-ts   skip the TypeScript step (no Node.js needed)

var check = args.Contains("--check");
var skipTs = args.Contains("--no-ts");
var root = FindRepositoryRoot();

var types = ProtocolSchema.Format(ProtocolSchema.BuildTypes());
var methods = ProtocolSchema.Format(ProtocolSchema.BuildMethods());
var outputs = new List<(string Path, string Content)>
{
    (ProtocolSchema.TypesFile, types),
    (ProtocolSchema.MethodsFile, methods),
};

// The extension bridge (SPEC-PHASE6 §2): its schema and the TypeScript types of the extension (own generator, no Node.js needed).
var bridge = ProtocolSchema.Format(ProtocolSchema.BuildBridge());
outputs.Add((ProtocolSchema.BridgeFile, bridge));
outputs.Add((BridgeTypeScriptGenerator.OutputFile, BridgeTypeScriptGenerator.Generate(bridge)));

// The Python files come from the schema text itself (the same input a reader of protocol/schema sees).
outputs.AddRange(PythonClientGenerator.Generate(types, methods));

var stale = 0;
foreach (var (relative, content) in outputs)
{
    var path = Path.Combine(root, relative);
    // Line endings do not count (a checkout may convert them); the files are written with LF.
    var current = File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : null;
    if (current == content.ReplaceLineEndings("\n"))
    {
        Console.WriteLine($"up to date  {relative}");
        continue;
    }

    if (check)
    {
        Console.Error.WriteLine($"OUT OF DATE {relative}");
        stale++;
        continue;
    }

    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, content);
    Console.WriteLine($"written     {relative}");
}

if (!skipTs)
{
    var web = Path.Combine(root, "src", "inspector-web");
    if (!Directory.Exists(Path.Combine(web, "node_modules", "json-schema-to-typescript")))
    {
        Console.Error.WriteLine("json-schema-to-typescript is not installed. Run: npm --prefix src/inspector-web ci");
        return 2;
    }

    var startInfo = new ProcessStartInfo("node")
    {
        WorkingDirectory = web,
        UseShellExecute = false,
    };
    startInfo.ArgumentList.Add(Path.Combine("scripts", "generate-protocol.mjs"));
    if (check)
    {
        startInfo.ArgumentList.Add("--check");
    }

    using var node = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start node.");
    await node.WaitForExitAsync();
    if (node.ExitCode != 0)
    {
        stale++;
    }
}

return stale == 0 ? 0 : 1;

static string FindRepositoryRoot()
{
    foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Uix.slnx")))
            {
                return dir.FullName;
            }
        }
    }

    throw new InvalidOperationException("Repository root (Uix.slnx) not found.");
}
