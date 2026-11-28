using System.Xml.Linq;
using Uix.Tests.Shared;

namespace Uix.Inspector.Tests;

/// <summary>Invariant 5: the Inspector knows only the protocol (Uix.Client/Uix.Protocol), nothing of the engine.</summary>
public class ArchitectureTests
{
    private static readonly string[] Forbidden = ["Uix.Core", "Uix.Driver.Uia", "Uix.Daemon", "Uix.Platform.Windows"];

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
}
