using System.Globalization;
using Uix.Core.Drivers;

namespace Uix.Driver.Ocr;

/// <summary>Cheap facts of a host element (the UIA element <c>ocr::</c> attaches to), read from its snapshot.</summary>
/// <param name="NativeWindow">The host's own window handle, 0 = none.</param>
public sealed record OcrHostInfo(NodeBounds? Bounds, bool IsOffscreen, int ProcessId, string? ProcessName, long NativeWindow);

/// <summary>
/// The host side for OCR (SPEC-PHASE5 §4.2): facts and fresh snapshots of host elements, and the host element of a window (for hit
/// tests). Real: the UIA driver in the daemon; tests: fakes. Never called on the OCR worker.
/// </summary>
public interface IOcrHostAccess
{
    /// <summary>The tech <c>ocr::</c> attaches to (<c>uia</c>).</summary>
    string HostTech { get; }

    /// <summary>Facts from the host's snapshot (no call into the target).</summary>
    OcrHostInfo Describe(INode host);

    /// <summary>A fresh snapshot of the host (current rectangle).</summary>
    /// <exception cref="ElementStaleException">The host is gone.</exception>
    ValueTask<INode> RefreshAsync(INode host, CancellationToken cancellationToken);

    /// <summary>The host element of a top-level window, <c>null</c> if there is none.</summary>
    ValueTask<INode?> FromWindowAsync(long window, CancellationToken cancellationToken);
}

/// <summary>
/// A host as OCR uses it: the element, its top-level window (visibility, identity, guard) and the visible part of its rectangle that
/// is recognised (SPEC-PHASE5 §4.4).
/// </summary>
/// <param name="Area">Host rectangle ∩ top-level window ∩ screens.</param>
/// <param name="Window">Rectangle of the top-level window when the host was resolved (identities are relative to it).</param>
public sealed record OcrHost(INode Node, long TopLevelWindow, int ProcessId, string? ProcessName, NodeBounds Area, NodeBounds Window);

/// <summary>Reference to an OCR element: pure data (nothing to release, ARCHITECTURE §6.4). Only passed back to the driver.</summary>
/// <param name="Line">The line itself (role <c>line</c>) or the word's line (role <c>word</c>).</param>
/// <param name="Word">The word (role <c>word</c>).</param>
public sealed record OcrHandle(OcrHost? Host, string Role, OcrLineBox? Line, OcrWordBox? Word)
{
    /// <summary>The driver root (never shown in the tree).</summary>
    public static OcrHandle DriverRoot { get; } = new(null, "root", null, null);

    public bool IsDriverRoot => Host is null;

    /// <summary>The text of a line or word, <c>null</c> for the region and the root.</summary>
    public string? Text => Word?.Text ?? Line?.Text;

    /// <summary>Rectangle of the element: word, line, or the recognised area of the region.</summary>
    public NodeBounds? Bounds => Word?.Bounds ?? Line?.Bounds ?? Host?.Area;

    /// <summary>
    /// SPEC-PHASE5 §4.3: top-level window + rectangle relative to it, quantised to 4 px + hash of the text. Independent of the host
    /// element a word was found through, so the same word under a window and under a pane of that window is the same element. The
    /// region is per host.
    /// </summary>
    public string Identity
    {
        get
        {
            if (Host is null)
            {
                return "ocr";
            }

            var window = Host.TopLevelWindow.ToString("X", CultureInfo.InvariantCulture);
            if (Role == OcrVocabulary.Region)
            {
                return $"region|{window}|{Host.Node.Identity}";
            }

            var bounds = Bounds!.Value;
            var x = Quantize(bounds.X - Host.Window.X);
            var y = Quantize(bounds.Y - Host.Window.Y);
            var w = Quantize(bounds.Width);
            var h = Quantize(bounds.Height);
            return string.Create(CultureInfo.InvariantCulture, $"{Role}|{window}|{x},{y},{w},{h}|{TextHash(Text ?? ""):x8}");
        }
    }

    /// <summary>The rectangle relative to the top-level window (for the stale check: same place within ± 3 px).</summary>
    public NodeBounds? RelativeBounds => Host is null || Bounds is not { } b ? null : new NodeBounds(b.X - Host.Window.X, b.Y - Host.Window.Y, b.Width, b.Height);

    /// <summary>FNV-1a over the UTF-16 code units (stable across processes, unlike <c>string.GetHashCode</c>).</summary>
    public static uint TextHash(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var hash = 2166136261u;
        foreach (var c in text)
        {
            hash = (hash ^ c) * 16777619u;
        }

        return hash;
    }

    private static int Quantize(int value) => (int)Math.Floor(value / 4.0);
}

/// <summary>An OCR element as a selector node: snapshot of one recognition (no call into anything).</summary>
public sealed class OcrNode : INode
{
    public OcrNode(OcrHandle handle)
    {
        Handle = handle ?? throw new ArgumentNullException(nameof(handle));
        Identity = handle.Identity;
    }

    public OcrHandle Handle { get; }

    public string Tech => OcrDriver.TechName;

    public string Role => Handle.IsDriverRoot ? "root" : Handle.Role;

    public string Identity { get; }

    public NodeBounds? Bounds => Handle.Bounds;

    public bool IsOffscreen => false;

    public bool IsDriverRoot => Handle.IsDriverRoot;

    public bool IsEntryRoot => Handle.Role == OcrVocabulary.Region;

    /// <summary>The region is attached to its host element (any element with a rectangle, not only windows; SPEC-PHASE5 §4.2).</summary>
    public INode? AttachHost => IsEntryRoot ? Handle.Host!.Node : null;

    public string? GetAttribute(string key) =>
        key.ToLowerInvariant() switch
        {
            OcrVocabulary.Name => Handle.Text,
            OcrVocabulary.FrameworkId => Handle.IsDriverRoot ? null : OcrVocabulary.Framework,
            _ => null,
        };

    public override string ToString() => $"ocr:{Role} \"{Handle.Text}\" {Bounds}";
}
