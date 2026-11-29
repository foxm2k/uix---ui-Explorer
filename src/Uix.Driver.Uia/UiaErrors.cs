using System.Runtime.InteropServices;
using FlaUI.Core.Exceptions;

namespace Uix.Driver.Uia;

/// <summary>The element no longer exists (window closed, control removed, process ended).</summary>
public sealed class ElementStaleException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The target cannot be automated from this process (UIPI: it runs with higher privileges).</summary>
public sealed class ElementAccessDeniedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Maps UIA/COM failures to the driver's error vocabulary (stale, access denied, timeout).</summary>
internal static class UiaErrors
{
    private const int UiaElementNotAvailable = unchecked((int)0x80040201);
    private const int RpcDisconnected = unchecked((int)0x80010108);
    private const int RpcServerDied = unchecked((int)0x80010007);
    private const int RpcServerDiedDne = unchecked((int)0x80010012);
    private const int RpcServerUnavailable = unchecked((int)0x800706BA);
    private const int RpcCallFailedDne = unchecked((int)0x800706BF);
    private const int InvalidWindowHandle = unchecked((int)0x80070578);
    private const int UiaTimeout = unchecked((int)0x80131505);
    private const int AccessDenied = unchecked((int)0x80070005);

    public const string ElevatedHint =
        "The target process runs with higher privileges than the Uix daemon (UIPI). Start the daemon elevated to inspect it.";

    /// <returns>The translated exception, or <c>null</c> if <paramref name="exception"/> is not a known UIA failure.</returns>
    public static Exception? Translate(Exception exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            switch (ex)
            {
                case ElementStaleException or ElementAccessDeniedException:
                    return null; // already translated
                case ElementNotAvailableException:
                    return Stale(exception);
                case { } managed when managed.GetType().FullName == "System.Windows.Automation.ElementNotAvailableException":
                    return Stale(exception); // UIA2 (managed client)
                case TimeoutException:
                    return ex == exception ? null : new TimeoutException("UI Automation call timed out.", exception);
                case UnauthorizedAccessException:
                    return new ElementAccessDeniedException(ElevatedHint, exception);
                case COMException com:
                    switch (com.HResult)
                    {
                        case UiaElementNotAvailable or RpcDisconnected or RpcServerDied or RpcServerDiedDne
                            or RpcServerUnavailable or RpcCallFailedDne or InvalidWindowHandle:
                            return Stale(exception);
                        case UiaTimeout:
                            return new TimeoutException("UI Automation call timed out (target not responding).", exception);
                        case AccessDenied:
                            return new ElementAccessDeniedException(ElevatedHint, exception);
                    }

                    break;
            }
        }

        return null;
    }

    private static ElementStaleException Stale(Exception inner) =>
        new("The element is no longer available (it was closed or removed).", inner);
}
