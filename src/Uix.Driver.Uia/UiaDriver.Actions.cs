using System.Drawing;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Identifiers;
using Uix.Platform.Windows;

namespace Uix.Driver.Uia;

/// <summary>What the action pipeline needs to know about a UIA element (SPEC-PHASE4 §6.1), read in one round trip.</summary>
/// <param name="HasKeyboardFocus"><c>null</c> = not readable.</param>
/// <param name="ValueIsReadOnly"><c>null</c> = no <c>Value</c> pattern or not readable.</param>
/// <param name="LegacyDefaultAction">MSAA default action name via <c>LegacyIAccessible</c>; <c>null</c> = none.</param>
/// <param name="TopLevelWindow">Root window of the element's nearest window (0 = none found).</param>
public sealed record UiaActionFacts(
    bool IsEnabled,
    bool IsOffscreen,
    ScreenRect? Bounds,
    bool IsKeyboardFocusable,
    bool? HasKeyboardFocus,
    bool IsPassword,
    string? FrameworkId,
    nint WindowHandle,
    int ProcessId,
    string Role,
    IReadOnlySet<string> Patterns,
    bool? ValueIsReadOnly,
    string? LegacyDefaultAction,
    nint TopLevelWindow);

/// <summary>Pattern names as <see cref="UiaActionFacts.Patterns"/> reports them.</summary>
public static class UiaPatternNames
{
    public const string Invoke = "Invoke";
    public const string Toggle = "Toggle";
    public const string SelectionItem = "SelectionItem";
    public const string ExpandCollapse = "ExpandCollapse";
    public const string LegacyIAccessible = "LegacyIAccessible";
    public const string Value = "Value";
    public const string Selection = "Selection";
    public const string ScrollItem = "ScrollItem";
    public const string ItemContainer = "ItemContainer";
}

public sealed partial class UiaDriver
{
    /// <summary>Reads the action facts of an element on its lane. Pure read: no focus, no scrolling.</summary>
    /// <exception cref="Uix.Core.Drivers.ElementStaleException">The element no longer exists.</exception>
    public Task<UiaActionFacts> ReadActionFactsAsync(object element, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var handle = Unwrap(element);
        return RunAsync(handle.Lane, ctx =>
        {
            AutomationElement updated;
            using (ctx.ActionCache.Activate())
            {
                updated = UiaContext.Refresh(handle.Element);
            }

            var library = ctx.Automation.PropertyLibrary;
            var framework = updated.FrameworkAutomationElement;
            var element = library.Element;
            var availability = library.PatternAvailability;
            var patterns = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (name, id) in new (string, PropertyId)[]
                     {
                         (UiaPatternNames.Invoke, availability.IsInvokePatternAvailable),
                         (UiaPatternNames.Toggle, availability.IsTogglePatternAvailable),
                         (UiaPatternNames.SelectionItem, availability.IsSelectionItemPatternAvailable),
                         (UiaPatternNames.ExpandCollapse, availability.IsExpandCollapsePatternAvailable),
                         (UiaPatternNames.LegacyIAccessible, availability.IsLegacyIAccessiblePatternAvailable),
                         (UiaPatternNames.Value, availability.IsValuePatternAvailable),
                         (UiaPatternNames.Selection, availability.IsSelectionPatternAvailable),
                         (UiaPatternNames.ScrollItem, availability.IsScrollItemPatternAvailable),
                         (UiaPatternNames.ItemContainer, availability.IsItemContainerPatternAvailable),
                     })
            {
                if (id != PropertyId.NotSupportedByFramework && TryRead(framework, id, out var available) && available is true)
                {
                    patterns.Add(name);
                }
            }

            var bounds = TryRead(framework, element.BoundingRectangle, out var rect) && rect is Rectangle r && !r.IsEmpty
                ? new ScreenRect(r.X, r.Y, r.Width, r.Height)
                : (ScreenRect?)null;
            var hwnd = TryRead(framework, element.NativeWindowHandle, out var nativeWindow) ? AsHandle(nativeWindow) : 0;
            var pid = TryRead(framework, element.ProcessId, out var processId) && processId is int p ? p : 0;
            var role = TryRead(framework, element.ControlType, out var controlType) && controlType is FlaUI.Core.Definitions.ControlType ct
                ? UiaRoles.FromControlType(ct)
                : "unknown";
            bool? readOnly = patterns.Contains(UiaPatternNames.Value) && TryRead(framework, library.Value.IsReadOnly, out var ro) && ro is bool b ? b : null;
            var defaultAction = patterns.Contains(UiaPatternNames.LegacyIAccessible) &&
                                TryRead(framework, library.LegacyIAccessible.DefaultAction, out var action) && action is string { Length: > 0 } s
                ? s
                : null;

            return new UiaActionFacts(
                IsEnabled: !TryRead(framework, element.IsEnabled, out var enabled) || enabled is not false, // unsupported = enabled
                IsOffscreen: TryRead(framework, element.IsOffscreen, out var offscreen) && offscreen is true,
                Bounds: bounds,
                IsKeyboardFocusable: TryRead(framework, element.IsKeyboardFocusable, out var focusable) && focusable is true,
                HasKeyboardFocus: TryRead(framework, element.HasKeyboardFocus, out var focus) && focus is bool f ? f : null,
                IsPassword: TryRead(framework, element.IsPassword, out var password) && password is true,
                FrameworkId: TryRead(framework, element.FrameworkId, out var fw) && fw is string { Length: > 0 } fws ? fws : null,
                WindowHandle: hwnd,
                ProcessId: pid,
                Role: role,
                Patterns: patterns,
                ValueIsReadOnly: readOnly,
                LegacyDefaultAction: defaultAction,
                TopLevelWindow: TopLevelWindowOf(ctx, updated, hwnd));
        }, timeout, cancellationToken);
    }

    /// <summary>Longest field text the recorder reads (as <c>action.type</c> takes at most).</summary>
    public const int MaxFieldText = 65536;

    /// <summary>
    /// The live value of a field for the recorder (SPEC-PHASE5 §6.2): <c>Value</c>, else the document text of the <c>Text</c> pattern.
    /// A password field (<c>IsPassword</c>, read live) is never read (CLAUDE.md invariant 19).
    /// </summary>
    /// <exception cref="Uix.Core.Drivers.ElementStaleException">The element no longer exists.</exception>
    public Task<Uix.Core.Actions.FieldValue> ReadFieldValueAsync(object element, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var handle = Unwrap(element);
        return RunAsync(handle.Lane, _ =>
        {
            using var live = FlaUI.Core.CacheRequest.ForceNoCache();
            var target = handle.Element;
            if (target.Properties.IsPassword.TryGetValue(out var secret) && secret)
            {
                return Uix.Core.Actions.FieldValue.Secret;
            }

            if (target.Patterns.Value.TryGetPattern(out var value))
            {
                return Uix.Core.Actions.FieldValue.Of(Limit(value.Value.ValueOrDefault));
            }

            return target.Patterns.Text.TryGetPattern(out var text)
                ? Uix.Core.Actions.FieldValue.Of(Limit(text.DocumentRange.GetText(MaxFieldText)))
                : Uix.Core.Actions.FieldValue.Unsupported;
        }, timeout, cancellationToken);

        static string? Limit(string? text) => text is { Length: > MaxFieldText } ? text[..MaxFieldText] : text;
    }

    /// <summary>
    /// UIA hit test at a point: whether the element there is <paramref name="element"/> or lies inside it (raw view, so a
    /// button's text block counts as the button). Runs on the lane of the process whose window is under the point.
    /// </summary>
    public async Task<bool> HitTestContainsAsync(object element, int x, int y, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var handle = Unwrap(element);
        var target = await RunAsync(handle.Lane, ctx =>
        {
            using (ctx.RuntimeIdCache.Activate())
            {
                return UiaContext.Refresh(handle.Element).Properties.RuntimeId.ValueOrDefault;
            }
        }, timeout, cancellationToken).ConfigureAwait(false);
        if (target is not { Length: > 0 })
        {
            return false;
        }

        return await RunAsync(LaneAt(x, y), ctx =>
        {
            using (ctx.RuntimeIdCache.Activate())
            {
                var walker = ctx.Walker(UiaTreeView.Raw);
                var depth = 0;
                for (var current = ctx.Automation.FromPoint(new Point(x, y)); current is not null && depth < MaxDepth; current = walker.GetParent(current), depth++)
                {
                    if (current.Properties.RuntimeId.ValueOrDefault is { } id && id.AsSpan().SequenceEqual(target))
                    {
                        return true;
                    }
                }

                return false;
            }
        }, timeout, cancellationToken).ConfigureAwait(false);
    }

    private static nint TopLevelWindowOf(UiaContext ctx, AutomationElement element, nint ownWindow)
    {
        if (ownWindow != 0)
        {
            return WindowProbe.RootOf(ownWindow);
        }

        using (ctx.WindowHandleCache.Activate())
        {
            var walker = ctx.Walker(UiaTreeView.Raw);
            var depth = 0;
            for (var current = walker.GetParent(element); current is not null && depth < MaxDepth; current = walker.GetParent(current), depth++)
            {
                if (current.Properties.NativeWindowHandle.ValueOrDefault is var hwnd && hwnd != 0)
                {
                    return WindowProbe.RootOf(hwnd);
                }
            }
        }

        return 0;
    }

    private static nint AsHandle(object? value) => value switch
    {
        nint n => n,
        int i => i,
        long l => (nint)l,
        _ => 0,
    };
}
