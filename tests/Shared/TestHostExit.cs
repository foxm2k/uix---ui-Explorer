using System.Runtime.CompilerServices;
using Uix.Platform.Windows;

namespace Uix.Tests.Shared;

/// <summary>
/// Ends every test host that uses UI Automation/COM in-process like <c>uix daemon</c> ends (S8, <see cref="ProcessExit"/>): once the test
/// platform is done – all results reported, <c>Main</c> returned, <see cref="Environment.ExitCode"/> latched – the process terminates
/// itself instead of running the native DLL-detach phase of a normal exit. In that phase a thread occasionally spun forever at 100 % CPU
/// (a test host with exit code set but never gone, <c>dotnet test</c> waiting for it: S8 daemon, S28 web, S29a OCR, S29b CDP; test-
/// hardening before S31, ARCHITECTURE §9). Neither Microsoft.Testing.Platform nor xUnit subscribe to <see cref="AppDomain.ProcessExit"/>,
/// so nothing of theirs is cut short. Registered first, it also skips every <see cref="AppDomain.ProcessExit"/> handler added later
/// (e.g. coverage collectors such as coverlet.msbuild or EventPipe flushing) – such tools need <c>UIX_TEST_NORMAL_EXIT=1</c>, which keeps
/// the normal exit (also to reproduce and analyse the spin).
/// </summary>
internal static class TestHostExit
{
#pragma warning disable CA2255 // The test host is the application: this must run before any test, without a call from test code.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Install()
    {
        if (Environment.GetEnvironmentVariable("UIX_TEST_NORMAL_EXIT") == "1")
        {
            return;
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) => ProcessExit.TerminateCurrent(Environment.ExitCode);
    }
}
