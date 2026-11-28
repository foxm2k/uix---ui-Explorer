using FlaUI.Core;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Uix.Platform.Windows;

namespace Uix.Driver.Uia;

/// <summary>Per-worker UIA state. Lives and is used only on its worker thread.</summary>
internal sealed class UiaContext : IDisposable
{
    private readonly Dictionary<int, string?> _processNames = [];
    private ITreeWalker? _controlViewWalker;

    public UiaContext(UiaDriverOptions options)
    {
        Automation = new UIA3Automation
        {
            ConnectionTimeout = options.ConnectionTimeout,
            TransactionTimeout = options.TransactionTimeout,
        };

        var props = Automation.PropertyLibrary.Element;
        ElementCache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        foreach (var property in new[]
                 {
                     props.ControlType, props.Name, props.AutomationId, props.ClassName, props.FrameworkId,
                     props.ProcessId, props.BoundingRectangle, props.IsOffscreen, props.RuntimeId, props.IsControlElement,
                 })
        {
            ElementCache.Add(property);
        }
    }

    public UIA3Automation Automation { get; }

    /// <summary>Walks the Control View (the default tree view, SPEC §6.3).</summary>
    public ITreeWalker ControlViewWalker => _controlViewWalker ??= Automation.TreeWalkerFactory.GetControlViewWalker();

    /// <summary>Properties fetched in one cross-process round trip.</summary>
    public CacheRequest ElementCache { get; }

    public string? GetProcessName(int pid)
    {
        if (!_processNames.TryGetValue(pid, out var name))
        {
            name = ProcessImage.TryGetImageName(pid);
            if (_processNames.Count > 512)
            {
                _processNames.Clear();
            }

            _processNames[pid] = name;
        }

        return name;
    }

    public void Dispose() => Automation.Dispose();
}
