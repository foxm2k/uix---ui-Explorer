using Uix.Core.Actions;
using Uix.Daemon.Actions;
using Uix.Driver.Cdp;
using Uix.Driver.Cdp.Actions;
using Uix.Driver.Msaa.Actions;
using Uix.Driver.Uia;
using Uix.Platform.Windows;

namespace Uix.Daemon.Windows;

/// <summary>
/// The executors of a daemon with actions: semantic UIA (S20: own action threads, D2 MSAA default action for WinForms), semantic CDP
/// (S21a: page events under a per-action grant) and hardware input. Created only through <see cref="ActionComposition.ExecutorFactory"/>, i.e. only with <c>--allow-actions</c> (invariant 8).
/// </summary>
public sealed class WindowsActionExecutors : IActionExecutors, IDisposable
{
    private readonly UiaActionExecutor _uia;
    private readonly CdpActionExecutor _cdp;
    private readonly WindowsHardwarePlatform _hardwarePlatform;

    public WindowsActionExecutors(UiaDriver driver, CdpDriver cdp, Win32UiThread ui, ActionRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _uia = new UiaActionExecutor(driver, MsaaWindowDefaultAction.Run);
        _cdp = new CdpActionExecutor(cdp, _uia.DeadCaptionPointsAsync);
        _hardwarePlatform = new WindowsHardwarePlatform(ui);
        Hardware = new HardwareExecutor(
            _hardwarePlatform, runtime.Platform, runtime.Drivers, Control, runtime.Policy, runtime.Log, runtime.PickerActive);
    }

    public IActionExecutor? Hardware { get; }

    public IActionExecutor? Semantic(string tech) => Control(tech) as IActionExecutor;

    private IActionTargetControl? Control(string tech) =>
        string.Equals(tech, UiaDriver.TechName, StringComparison.OrdinalIgnoreCase) ? _uia :
        string.Equals(tech, CdpDriver.TechName, StringComparison.OrdinalIgnoreCase) ? _cdp :
        null;

    public void Dispose() => _hardwarePlatform.Dispose();
}
