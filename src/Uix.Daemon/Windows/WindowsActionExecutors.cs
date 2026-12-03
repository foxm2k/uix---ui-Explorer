using Uix.Core.Actions;
using Uix.Daemon.Actions;
using Uix.Driver.Msaa.Actions;
using Uix.Driver.Uia;
using Uix.Platform.Windows;

namespace Uix.Daemon.Windows;

/// <summary>
/// The executors of a daemon with actions (S20): semantic UIA (own action threads, D2 MSAA default action for WinForms) and hardware
/// input. Created only through <see cref="ActionComposition.ExecutorFactory"/>, i.e. only with <c>--allow-actions</c> (invariant 8).
/// </summary>
public sealed class WindowsActionExecutors : IActionExecutors, IDisposable
{
    private readonly UiaActionExecutor _uia;
    private readonly WindowsHardwarePlatform _hardwarePlatform;

    public WindowsActionExecutors(UiaDriver driver, Win32UiThread ui, ActionRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _uia = new UiaActionExecutor(driver, MsaaWindowDefaultAction.Run);
        _hardwarePlatform = new WindowsHardwarePlatform(ui);
        Hardware = new HardwareExecutor(
            _hardwarePlatform, runtime.Platform, runtime.Drivers,
            tech => string.Equals(tech, UiaDriver.TechName, StringComparison.OrdinalIgnoreCase) ? _uia : null,
            runtime.Policy, runtime.Log, runtime.PickerActive);
    }

    public IActionExecutor? Hardware { get; }

    public IActionExecutor? Semantic(string tech) =>
        string.Equals(tech, UiaDriver.TechName, StringComparison.OrdinalIgnoreCase) ? _uia : null;

    public void Dispose() => _hardwarePlatform.Dispose();
}
