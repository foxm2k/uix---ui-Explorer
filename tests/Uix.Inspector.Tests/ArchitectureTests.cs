using System.Xml.Linq;
using Uix.Tests.Shared;

namespace Uix.Inspector.Tests;

/// <summary>Invariant 5: the Inspector knows only the protocol (Uix.Client/Uix.Protocol), nothing of the engine.</summary>
public class ArchitectureTests
{
    private static readonly string[] Forbidden = ["Uix.Core", "Uix.Driver.Uia", "Uix.Driver.Cdp", "Uix.Daemon", "Uix.Platform.Windows"];

    [Fact]
    public void Inspector_assembly_does_not_reference_engine_assemblies()
    {
        var references = typeof(InspectorOptions).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        Assert.Contains("Uix.Client", references);
        foreach (var name in Forbidden)
        {
            Assert.DoesNotContain(name, references);
        }
    }

    [Fact]
    public void Inspector_project_references_only_the_client()
    {
        var project = XDocument.Load(Path.Combine(RepoPaths.Root, "src", "Uix.Inspector", "Uix.Inspector.csproj"));
        var references = project.Descendants("ProjectReference").Select(r => Path.GetFileNameWithoutExtension((string)r.Attribute("Include")!)).ToArray();
        Assert.Equal(["Uix.Client"], references);
    }

    /// <summary>
    /// Foreign drivers (S15 CDP) depend only on Core and Platform (ARCHITECTURE §2): never on the UIA driver, FlaUI or the daemon,
    /// and they bring no new NuGet dependency (the CDP client is built on .NET's own WebSocket and JSON).
    /// </summary>
    [Fact]
    public void Cdp_driver_references_only_core_and_platform()
    {
        var project = XDocument.Load(Path.Combine(RepoPaths.Root, "src", "Uix.Driver.Cdp", "Uix.Driver.Cdp.csproj"));
        var references = project.Descendants("ProjectReference").Select(r => Path.GetFileNameWithoutExtension((string)r.Attribute("Include")!)).Order().ToArray();
        Assert.Equal(["Uix.Core", "Uix.Platform.Windows"], references);
        Assert.Empty(project.Descendants("PackageReference"));
    }
}
