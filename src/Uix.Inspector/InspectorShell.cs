namespace Uix.Inspector;

/// <summary>Fixed names of the shell.</summary>
internal static class InspectorShell
{
    /// <summary>
    /// Virtual host of the built frontend (<c>SetVirtualHostNameToFolderMapping</c>). The <c>.example</c> TLD is reserved,
    /// so the name can never collide with a real site.
    /// </summary>
    public const string AppHost = "inspector.uix.example";

    public const string AppOrigin = "https://" + AppHost;

    public static Uri AppStartUri { get; } = new(AppOrigin + "/index.html");

    /// <summary>WebView2 profile, outside the install folder (which may be read-only).</summary>
    public static string UserDataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "Inspector", "WebView2");

    /// <summary>True if <paramref name="uri"/> belongs to the page origin (scheme, host and port equal).</summary>
    public static bool IsSameOrigin(string? uri, string origin) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
        && string.Equals(InspectorOptions.OriginOf(parsed), origin, StringComparison.OrdinalIgnoreCase);
}
