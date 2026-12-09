using Uix.Core.Actions;
using Uix.Daemon.Actions;
using Uix.Driver.Cdp;
using Uix.Driver.Cdp.Actions;
using Uix.Driver.Java;
using Uix.Driver.Java.Actions;
using Uix.Driver.Msaa;
using Uix.Driver.Msaa.Actions;
using Uix.Driver.Ocr;
using Uix.Driver.Ocr.Actions;
using Uix.Driver.Sap;
using Uix.Driver.Sap.Actions;
using Uix.Driver.Uia;
using Uix.Driver.Web;
using Uix.Driver.Web.Actions;
using Uix.Platform.Windows;

namespace Uix.Daemon.Windows;

/// <summary>
/// The executors of a daemon with actions: semantic UIA (S20: own action threads, D2 MSAA default action for WinForms), semantic CDP
/// (S21a: page events under a per-action grant), semantic MSAA (S21b: STA lanes) and Java (S21b: the bridge's call thread) and
/// hardware input; web pages (S29a) through the extension's content script, with the policy's allowedOrigins checked again before
/// every command; SAP GUI (S30b) on its STA lanes under a grant per action; OCR text (S25) only has the hardware path, with a target control that neither scrolls nor focuses. Created only through <see cref="ActionComposition.ExecutorFactory"/>, i.e. only with <c>--allow-actions</c> (invariant 8).
/// </summary>
public sealed class WindowsActionExecutors : IActionExecutors, IDisposable
{
    private readonly UiaActionExecutor _uia;
    private readonly CdpActionExecutor _cdp;
    private readonly MsaaActionExecutor _msaa;
    private readonly JavaActionExecutor _java;
    private readonly OcrActionTargetControl _ocr;
    private readonly WebActionExecutor _web;
    private readonly SapActionExecutor _sap;
    private readonly WindowsHardwarePlatform _hardwarePlatform;

    public WindowsActionExecutors(
        UiaDriver driver, CdpDriver cdp, MsaaDriver msaa, JavaDriver java, WebDriver web, SapDriver sap, Win32UiThread ui, ActionRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _uia = new UiaActionExecutor(driver, MsaaWindowDefaultAction.Run);
        _cdp = new CdpActionExecutor(cdp, _uia.DeadCaptionPointsAsync);
        _msaa = new MsaaActionExecutor(msaa, _uia.DeadCaptionPointsAsync);
        _java = new JavaActionExecutor(java, _uia.DeadCaptionPointsAsync);
        _ocr = new OcrActionTargetControl(_uia.DeadCaptionPointsAsync);
        _web = new WebActionExecutor(web, runtime.Policy.AllowsOrigin, _uia.DeadCaptionPointsAsync);
        _sap = new SapActionExecutor(sap, _uia.DeadCaptionPointsAsync);
        _hardwarePlatform = new WindowsHardwarePlatform(ui);
        Hardware = new HardwareExecutor(
            _hardwarePlatform, runtime.Platform, runtime.Drivers, Control, runtime.Policy, runtime.Log, runtime.PickerActive);
    }

    public IActionExecutor? Hardware { get; }

    public IActionExecutor? Semantic(string tech) => Control(tech) as IActionExecutor;

    private IActionTargetControl? Control(string tech) =>
        string.Equals(tech, UiaDriver.TechName, StringComparison.OrdinalIgnoreCase) ? _uia :
        string.Equals(tech, CdpDriver.TechName, StringComparison.OrdinalIgnoreCase) ? _cdp :
        string.Equals(tech, MsaaDriver.TechName, StringComparison.OrdinalIgnoreCase) ? _msaa :
        string.Equals(tech, JavaDriver.TechName, StringComparison.OrdinalIgnoreCase) ? _java :
        string.Equals(tech, OcrDriver.TechName, StringComparison.OrdinalIgnoreCase) ? _ocr :
        string.Equals(tech, WebDriver.TechName, StringComparison.OrdinalIgnoreCase) ? _web :
        string.Equals(tech, SapDriver.TechName, StringComparison.OrdinalIgnoreCase) ? _sap :
        null;

    public void Dispose() => _hardwarePlatform.Dispose();
}
