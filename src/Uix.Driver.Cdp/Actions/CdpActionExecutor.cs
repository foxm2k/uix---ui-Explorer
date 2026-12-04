using System.Text.Json;
using System.Text.Json.Nodes;
using Uix.Core.Actions;
using Uix.Core.Drivers;

namespace Uix.Driver.Cdp.Actions;

/// <summary>
/// Semantic CDP actions (SPEC-PHASE4 §5, §6.2): mouse and key events in the page (<c>Input.dispatchMouseEvent/dispatchKeyEvent</c>,
/// no OS mouse, no foreground), <c>DOM.focus</c> + <c>Input.insertText</c> for typing (also into closed shadow roots and
/// out-of-process iframes), <c>selectOption</c> from the fixed function catalog for <c>select</c>. Every action-tier command goes out
/// under a <see cref="CdpActionGrant"/> for the target page that lives only for this action. Mouse events use CSS pixels of the
/// main frame's viewport and go to the page's session (Chromium routes them into OOPIFs, probe P4).
/// <para>
/// At most one execution (CLAUDE.md invariant 17): once an event went out, nothing is retried. A dispatch that does not return
/// within <see cref="DispatchTimeout"/> (e.g. the page opens <c>alert()</c> or blocks its renderer) counts as dispatched (warning
/// <c>TargetBusy</c>); whatever it pressed is released anyway (posted, the renderer queues it). Exists only in a daemon with
/// actions (invariant 8); the hardware executor uses it as <see cref="IActionTargetControl"/> for CDP elements.
/// </para>
/// </summary>
/// <param name="deadCaptionPoints">Dead title-bar points of the browser window for hardware keyboard activation (UIA, D1); <c>null</c> = none.</param>
public sealed class CdpActionExecutor(CdpDriver driver, Func<long, CancellationToken, ValueTask<IReadOnlyList<ActionPoint>>>? deadCaptionPoints = null)
    : IActionExecutor, IActionTargetControl
{
    public const string TargetBusy = "TargetBusy";
    public const string VerifyMismatch = "VerifyMismatch";

    /// <summary>A dispatching command that takes longer counts as dispatched (SPEC-PHASE4 §5.1, 1 s).</summary>
    public TimeSpan DispatchTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Time limit of a read after the dispatch (verification); never the request's cancellation.</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public async ValueTask<ActionExecution> ExecuteAsync(INode node, ActionRequest request, ActionPlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Mode != ActionMode.Semantic)
        {
            throw new ActionNotActionableException("unsupported", "The cdp executor carries out semantic actions only.", TimeSpan.Zero, 1);
        }

        // A capture of its own: the action must see the page as it is now (a navigation since the waiter's last look → stale).
        var handle = TargetHandle(node);
        var target = await PrepareAsync(handle, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        using (target.Grant)
        {
            return await new Run(this, target, request, cancellationToken).ExecuteAsync().ConfigureAwait(false);
        }
    }

    // ---- IActionTargetControl (hardware input on CDP elements) ----

    public async ValueTask<bool> ScrollIntoViewAsync(INode node, CancellationToken cancellationToken)
    {
        var target = await PrepareAsync(TargetHandle(node), CdpBrowser.FreshLifetime, cancellationToken).ConfigureAwait(false);
        using (target.Grant)
        {
            return await ScrollAsync(target, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask<bool> FocusAsync(INode node, CancellationToken cancellationToken)
    {
        var handle = TargetHandle(node);
        var target = await PrepareAsync(handle, CdpBrowser.FreshLifetime, cancellationToken).ConfigureAwait(false);
        using (target.Grant)
        {
            try
            {
                await target.Browser.SendActionAsync(target.Grant, CdpMethods.DomFocus, NodeParameters(target.Dom), target.Dom.SessionId, cancellationToken).ConfigureAwait(false);
            }
            catch (CdpErrorException)
            {
                return false; // not focusable
            }
        }

        return await IsFocusedAsync(handle).ConfigureAwait(false) == true;
    }

    public async ValueTask<string?> ReadValueAsync(INode node, CancellationToken cancellationToken)
    {
        var (_, _, dom) = await driver.ResolveAsync(TargetHandle(node), TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
        return CdpActionableDriver.CurrentValue(dom);
    }

    public ValueTask<IReadOnlyList<ActionPoint>> DeadCaptionPointsAsync(long topLevelWindow, CancellationToken cancellationToken) =>
        deadCaptionPoints?.Invoke(topLevelWindow, cancellationToken) ?? ValueTask.FromResult<IReadOnlyList<ActionPoint>>([]);

    // ---- internals ----

    private static CdpHandle TargetHandle(INode node)
    {
        var handle = CdpActionableDriver.Handle(node);
        return handle.IsDriverRoot || handle.IsEntryRoot
            ? throw new ActionNotActionableException("unsupported", "Actions need an element of the page, not the page itself.", TimeSpan.Zero, 1)
            : handle;
    }

    /// <summary>Browser, snapshot, node and the page's session, plus a grant for this page only.</summary>
    private async Task<Target> PrepareAsync(CdpHandle handle, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        var (browser, snapshot, dom) = await driver.ResolveAsync(handle, maxAge, cancellationToken).ConfigureAwait(false);
        string session;
        try
        {
            session = await browser.SessionAsync(snapshot.Page.TargetId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (CdpDriver.IsBrowserFailure(ex))
        {
            throw new ElementStaleException($"The page of this element is gone ({ex.Message}).", ex);
        }

        return new Target(handle, browser, snapshot, dom, session, browser.Grant(session));
    }

    /// <summary><c>DOM.scrollIntoViewIfNeeded</c> for an element that has a layout box but lies outside the visible area.</summary>
    private static async Task<bool> ScrollAsync(Target target, CancellationToken cancellationToken)
    {
        if (target.Dom.Bounds is not { IsEmpty: false })
        {
            return false;
        }

        try
        {
            await target.Browser.SendActionAsync(target.Grant, CdpMethods.DomScrollIntoViewIfNeeded, NodeParameters(target.Dom), target.Dom.SessionId, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (CdpErrorException)
        {
            return false;
        }
    }

    /// <summary>The node's accessibility state <c>focused</c> in a fresh snapshot (<c>null</c> = not readable).</summary>
    private async Task<bool?> IsFocusedAsync(CdpHandle handle)
    {
        using var limit = new CancellationTokenSource(ReadTimeout);
        try
        {
            var (browser, _, dom) = await driver.ResolveAsync(handle, TimeSpan.Zero, limit.Token).ConfigureAwait(false);
            var ax = await browser.ReadAxStatesAsync(dom, limit.Token).ConfigureAwait(false);
            return ax.Ignored ? null : ax.Flag("focused") ?? false;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or ElementStaleException || CdpDriver.IsBrowserFailure(ex))
        {
            return null;
        }
    }

    /// <summary>The value an element shows after the action, read with its own time limit; <c>null</c> = not readable.</summary>
    private async Task<(DomNode? Node, string? Value)> ReadAfterAsync(CdpHandle handle)
    {
        using var limit = new CancellationTokenSource(ReadTimeout);
        try
        {
            var (_, _, dom) = await driver.ResolveAsync(handle, TimeSpan.Zero, limit.Token).ConfigureAwait(false);
            return (dom, CdpActionableDriver.CurrentValue(dom));
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or ElementStaleException || CdpDriver.IsBrowserFailure(ex))
        {
            return (null, null);
        }
    }

    private static JsonObject NodeParameters(DomNode dom) => new() { ["backendNodeId"] = dom.BackendNodeId };

    private sealed record Target(CdpHandle Handle, CdpBrowser Browser, PageSnapshot Snapshot, DomNode Dom, string PageSession, CdpActionGrant Grant);

    /// <summary>One action: what it pressed (to release it on every path) and whether anything reached the page yet.</summary>
    private sealed class Run(CdpActionExecutor owner, Target target, ActionRequest request, CancellationToken cancellationToken)
    {
        private readonly List<string> _warnings = [];
        private readonly Stack<(string Session, JsonObject Release)> _pressed = new();
        private bool _begun;

        private CdpBrowser Browser => target.Browser;

        public async Task<ActionExecution> ExecuteAsync()
        {
            try
            {
                bool? verified = request.Kind switch
                {
                    ActionKind.Click or ActionKind.Invoke => await ClickAsync().ConfigureAwait(false),
                    ActionKind.Type => await TypeAsync().ConfigureAwait(false),
                    ActionKind.SendKeys => await SendKeysAsync().ConfigureAwait(false),
                    ActionKind.Select => await SelectAsync().ConfigureAwait(false),
                    ActionKind.Focus => await FocusAsync().ConfigureAwait(false),
                    _ => throw new ActionNotActionableException("unsupported", "This action has no cdp implementation.", TimeSpan.Zero, 1),
                };
                return new ActionExecution(Verified: verified, Warnings: _warnings);
            }
            catch (TimeoutException) when (_begun)
            {
                // The page did not acknowledge in time (dialog, blocked renderer): dispatched, never retried (invariant 17).
                await ReleaseAsync().ConfigureAwait(false);
                return new ActionExecution(Dispatched: true, Warnings: [TargetBusy]);
            }
            catch (Exception ex) when (_begun && ex is not ActionFailedException)
            {
                await ReleaseAsync().ConfigureAwait(false);
                var reason = ex is OperationCanceledException ? "cancelled" : "driverError";
                throw new ActionFailedException(reason, $"The action stopped after part of it reached the page ({ex.GetType().Name}).", partial: true, ex);
            }
            catch (Exception ex) when (!_begun && CdpDriver.IsBrowserFailure(ex))
            {
                throw new ElementStaleException($"The browser or page of this element is gone ({ex.Message}).", ex);
            }
            finally
            {
                await ReleaseAsync().ConfigureAwait(false);
            }
        }

        // ---- click / invoke ----

        private async Task<bool?> ClickAsync()
        {
            var (snapshot, dom) = await InViewAsync().ConfigureAwait(false);
            if (snapshot.Metrics is not { Visible: true } metrics || snapshot.Page.Widget is not { } widget || dom.IsOffscreen || dom.Bounds is not { IsEmpty: false } bounds)
            {
                throw new ActionNotActionableException("notVisible", "The element is not visible in the page; nothing was clicked.", TimeSpan.Zero, 1);
            }

            var point = ActionabilityRules.ClickPoint(bounds, request.Offset)
                ?? throw new ActionNotActionableException("unsupported", "The offset lies outside the element; nothing was clicked.", TimeSpan.Zero, 1);

            // receivesEvents right before the events (a scroll or the page itself may have moved something over it).
            var hit = await Browser.HitTestAsync(snapshot, point.X, point.Y, cancellationToken, respectPointerEvents: true).ConfigureAwait(false);
            if (hit is null || !IsSelfOrDescendant(hit, dom))
            {
                throw new ActionNotActionableException("occluded", "Another element covers the click point in the page; nothing was clicked.", TimeSpan.Zero, 1);
            }

            var (x, y) = CdpGeometry.ToCss(point.X, point.Y, metrics, widget.Viewport.X, widget.Viewport.Y);
            var modifiers = CdpKeys.Bits(request.Modifiers);
            var (button, buttons) = request.Button switch
            {
                ClickButton.Right => ("right", 2),
                ClickButton.Middle => ("middle", 4),
                _ => ("left", 1),
            };
            JsonObject Mouse(string type, int clickCount, int pressed) => new()
            {
                ["type"] = type,
                ["x"] = x,
                ["y"] = y,
                ["modifiers"] = modifiers,
                ["button"] = type == "mouseMoved" ? "none" : button,
                ["buttons"] = pressed,
                ["clickCount"] = clickCount,
                ["pointerType"] = "mouse",
            };

            await DispatchAsync(CdpMethods.InputDispatchMouseEvent, Mouse("mouseMoved", 0, 0), target.PageSession).ConfigureAwait(false);
            for (var count = 1; count <= request.ClickCount; count++)
            {
                await PressAsync(CdpMethods.InputDispatchMouseEvent, Mouse("mousePressed", count, buttons), Mouse("mouseReleased", count, 0)).ConfigureAwait(false);
                await ReleaseOneAsync().ConfigureAwait(false);
            }

            return null;
        }

        /// <summary>A fresh view of the target, scrolled into the visible area first if it has a box outside it.</summary>
        private async Task<(PageSnapshot Snapshot, DomNode Dom)> InViewAsync()
        {
            if (target.Dom.IsOffscreen && target.Snapshot.Metrics is { Visible: true } && await ScrollAsync(target, cancellationToken).ConfigureAwait(false))
            {
                var (_, snapshot, dom) = await owner.ResolveAgainAsync(target.Handle, cancellationToken).ConfigureAwait(false);
                return (snapshot, dom);
            }

            return (target.Snapshot, target.Dom);
        }

        // ---- type ----

        private async Task<bool?> TypeAsync()
        {
            var dom = target.Dom;
            var text = request.Text!;
            if (dom.IsSecretField && !request.Sensitive)
            {
                // The guard saw a normal field (sensitiveInput, audit text): never type into what became a secret field since.
                throw new ElementStaleException("The field turned into a sensitive field after the checks; nothing was typed.");
            }

            var secret = dom.IsSecretField || request.Sensitive;
            var before = !request.Replace && !secret ? CdpActionableDriver.CurrentValue(dom) : null;
            await FocusNodeAsync(dom).ConfigureAwait(false);
            if (request.Replace)
            {
                await KeyAsync(CdpKeys.Of("A"), CdpKeys.CtrlBit, "selectAll").ConfigureAwait(false);
                await KeyAsync(CdpKeys.Of("Delete"), 0).ConfigureAwait(false);
                if (!secret && (await owner.ReadAfterAsync(target.Handle).ConfigureAwait(false)).Value is { Length: > 0 })
                {
                    throw new ActionFailedException("driverError", "Select all and Delete did not empty the field; nothing was typed.", partial: true);
                }
            }
            else
            {
                await KeyAsync(CdpKeys.Of("End"), CdpKeys.CtrlBit, "moveToEndOfDocument").ConfigureAwait(false);
            }

            // Long texts take the renderer a while: the dispatch limit grows with the length (65536 units: ~4 s).
            var limit = owner.DispatchTimeout + TimeSpan.FromMilliseconds(text.Length / 20.0);
            await DispatchAsync(CdpMethods.InputInsertText, new JsonObject { ["text"] = text }, target.PageSession, limit).ConfigureAwait(false);
            if (secret || (!request.Replace && before is null))
            {
                return null; // never read back a secret; appending to an unreadable value cannot be checked
            }

            var (node, actual) = await owner.ReadAfterAsync(target.Handle).ConfigureAwait(false);
            if (node is null || actual is null)
            {
                return null;
            }

            var expected = request.Replace ? text : before + text;
            if (node.Role == "input")
            {
                expected = expected.Replace("\r", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal); // single-line fields drop line breaks
            }

            var same = string.Equals(Normalize(actual), Normalize(expected), StringComparison.Ordinal);
            if (!same)
            {
                _warnings.Add(VerifyMismatch);
            }

            return same;
        }

        // ---- sendKeys ----

        private async Task<bool?> SendKeysAsync()
        {
            await FocusNodeAsync(target.Dom).ConfigureAwait(false);
            foreach (var chord in request.Keys!.Chords)
            {
                var bits = 0;
                foreach (var modifier in CdpKeys.ModifierKeys(chord.Modifiers))
                {
                    bits |= modifier == CdpKeys.Control ? CdpKeys.CtrlBit : modifier == CdpKeys.Alt ? CdpKeys.AltBit : CdpKeys.ShiftBit;
                    await PressAsync(CdpMethods.InputDispatchKeyEvent, CdpKeys.Down(modifier, bits), CdpKeys.Up(modifier, bits)).ConfigureAwait(false);
                }

                for (var i = 0; i < chord.Count; i++)
                {
                    await KeyAsync(CdpKeys.Of(chord.Key), bits).ConfigureAwait(false);
                }

                while (_pressed.Count > 0)
                {
                    await ReleaseOneAsync().ConfigureAwait(false);
                }
            }

            return null;
        }

        // ---- select ----

        private async Task<bool?> SelectAsync()
        {
            var option = OptionOf(target.Dom);
            JsonElement resolved;
            // Known limit: if resolveNode times out and answers late, that one remote object stays alive until the page navigates
            // (releasing a whole object group is not on the allowlist); it holds only a reference to an <option>.
            try
            {
                resolved = await Browser.SendActionAsync(target.Grant, CdpMethods.DomResolveNode,
                    new JsonObject { ["backendNodeId"] = option.BackendNodeId, ["objectGroup"] = "uix-action" }, option.SessionId, cancellationToken).ConfigureAwait(false);
            }
            catch (CdpErrorException ex)
            {
                throw new ElementStaleException($"The option is no longer in the page ({ex.Message}).", ex);
            }

            var objectId = resolved.TryGetProperty("object", out var remote) && remote.TryGetProperty("objectId", out var id) ? id.GetString() : null;
            if (objectId is null)
            {
                throw new ElementStaleException("The option could not be resolved in the page.");
            }

            try
            {
                await DispatchAsync(CdpMethods.RuntimeCallFunctionOn, new JsonObject
                {
                    ["functionDeclaration"] = CdpActionFunctions.SelectOption,
                    ["objectId"] = objectId,
                    ["arguments"] = new JsonArray(new JsonObject { ["value"] = request.Additive }),
                    ["returnByValue"] = true,
                    ["silent"] = true,
                }, option.SessionId).ConfigureAwait(false);
            }
            finally
            {
                // Never waited for: the page may be busy in its change handler.
                await Browser.PostActionAsync(target.Grant, CdpMethods.RuntimeReleaseObject, new JsonObject { ["objectId"] = objectId }, option.SessionId).ConfigureAwait(false);
            }

            var (_, snapshot, _) = await owner.ResolveAfterAsync(target.Handle).ConfigureAwait(false);
            if (snapshot?.Find(option.TargetId, option.BackendNodeId) is not { } after)
            {
                return null;
            }

            if (!after.IsSelected)
            {
                _warnings.Add(VerifyMismatch);
            }

            return after.IsSelected;
        }

        /// <summary>The option to select: the target itself, or the item of a select named by <c>itemText</c>/<c>itemNth</c>.</summary>
        private DomNode OptionOf(DomNode dom)
        {
            if (dom.Role == "option")
            {
                return dom;
            }

            var options = dom.Descendants().Where(n => n.Kind == DomKind.Element && n.Role == "option").ToArray();
            DomNode? option;
            string wanted;
            if (request.ItemText is { } itemText)
            {
                option = options.FirstOrDefault(o => string.Equals(OptionText(o), itemText, StringComparison.Ordinal));
                wanted = $"'{itemText}'";
            }
            else
            {
                var selectable = options.Where(o => o.GetAttribute("disabled") is null && o.Parent?.GetAttribute("disabled") is null).ToArray();
                var nth = request.ItemNth ?? 0;
                option = nth >= 1 && nth <= selectable.Length ? selectable[nth - 1] : null;
                wanted = $"number {nth} (of {selectable.Length} selectable)";
            }

            if (option is null)
            {
                throw new ActionNotActionableException("notFound", $"The select has no option {wanted}; nothing was selected.", TimeSpan.Zero, 1);
            }

            if (option.GetAttribute("disabled") is not null || (option.Parent?.Role == "optgroup" && option.Parent.GetAttribute("disabled") is not null))
            {
                throw new ActionNotActionableException("notEnabled", "The option is disabled; nothing was selected.", TimeSpan.Zero, 1);
            }

            return option;
        }

        /// <summary>The text an option shows: its <c>label</c>, else its own text (whitespace collapsed, like <c>option.text</c>).</summary>
        private static string OptionText(DomNode option) => option.GetAttribute("label") is { Length: > 0 } label ? label : option.Text;

        // ---- focus ----

        private async Task<bool?> FocusAsync()
        {
            await FocusNodeAsync(target.Dom).ConfigureAwait(false);
            var focused = await owner.IsFocusedAsync(target.Handle).ConfigureAwait(false);
            if (focused == false)
            {
                _warnings.Add(VerifyMismatch);
            }

            return focused;
        }

        // ---- sending ----

        /// <summary><c>DOM.focus</c> in the node's own session; a node that cannot take the focus changes nothing.</summary>
        private async Task FocusNodeAsync(DomNode dom)
        {
            try
            {
                await DispatchAsync(CdpMethods.DomFocus, NodeParameters(dom), dom.SessionId).ConfigureAwait(false);
            }
            catch (CdpErrorException ex) when (!_begun)
            {
                throw new ActionNotActionableException("unsupported", $"The element cannot take the focus ({ex.Message}); nothing was done.", TimeSpan.Zero, 1);
            }
        }

        /// <summary>One key press: down (with editing commands) and up; the up is posted on every failure path.</summary>
        private async Task KeyAsync(CdpKey key, int modifiers, params string[] commands)
        {
            await PressAsync(CdpMethods.InputDispatchKeyEvent, CdpKeys.Down(key, modifiers, commands), CdpKeys.Up(key, modifiers)).ConfigureAwait(false);
            await ReleaseOneAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// A command that acts on the page, with the dispatch limit. From here on the action has begun (no retry); only a first command
        /// that never reached the page (refused before sending, session known to hang) or that the browser refused (an error answer)
        /// has changed nothing.
        /// </summary>
        private async Task DispatchAsync(string method, JsonObject parameters, string session, TimeSpan? limit = null)
        {
            var first = !_begun;
            _begun = true;
            try
            {
                await Browser.SendActionAsync(target.Grant, method, parameters, session, cancellationToken, limit ?? owner.DispatchTimeout).ConfigureAwait(false);
            }
            catch (Exception ex) when (first && NeverArrived(ex))
            {
                _begun = false;
                throw;
            }
        }

        /// <summary>
        /// Presses a button or key (on the page session). The release is on the stack before the press is sent, so every path after a
        /// sent press releases it (CLAUDE.md invariant 20); a press that never arrived leaves nothing to release.
        /// </summary>
        private async Task PressAsync(string method, JsonObject press, JsonObject release)
        {
            _pressed.Push((target.PageSession, release));
            try
            {
                await DispatchAsync(method, press, target.PageSession).ConfigureAwait(false);
            }
            catch (Exception ex) when (NeverArrived(ex))
            {
                _pressed.Pop();
                throw;
            }
        }

        /// <summary>
        /// Releases the most recent press. It leaves the stack only once it was sent; if it could not be sent (the session hangs since
        /// another command), <see cref="ReleaseAsync"/> posts it on the way out.
        /// </summary>
        private async Task ReleaseOneAsync()
        {
            var (session, release) = _pressed.Peek();
            try
            {
                await Browser.SendActionAsync(target.Grant, release["type"]?.GetValue<string>() == "keyUp" ? CdpMethods.InputDispatchKeyEvent : CdpMethods.InputDispatchMouseEvent,
                    release, session, cancellationToken, owner.DispatchTimeout).ConfigureAwait(false);
            }
            catch (Exception ex) when (!NeverArrived(ex))
            {
                _pressed.Pop(); // sent (no answer in time, cancelled while waiting for it) or the browser is gone
                throw;
            }

            _pressed.Pop();
        }

        /// <summary>
        /// The command did not reach the page or did not act: refused before sending, not sent because the session hangs, or an error
        /// answer of the browser. Cancellation of an action command only hits the wait for its answer (it was sent, CdpConnection).
        /// </summary>
        private static bool NeverArrived(Exception ex) => ex is CdpSessionHungException or CdpForbiddenException or CdpErrorException;

        /// <summary>Posts the release of everything still pressed, newest first (CLAUDE.md invariant 20), even to a hung page.</summary>
        private async Task ReleaseAsync()
        {
            while (_pressed.Count > 0)
            {
                var (session, release) = _pressed.Pop();
                try
                {
                    await Browser.PostActionAsync(target.Grant, release["type"]?.GetValue<string>() == "keyUp" ? CdpMethods.InputDispatchKeyEvent : CdpMethods.InputDispatchMouseEvent,
                        release, session).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not CdpForbiddenException)
                {
                    // the browser is gone: nothing is pressed any more
                }
            }
        }

        private static string Normalize(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        private static bool IsSelfOrDescendant(DomNode node, DomNode ancestor)
        {
            for (var current = node; current is not null; current = current.Parent)
            {
                if (ReferenceEquals(current, ancestor))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private async Task<(CdpBrowser Browser, PageSnapshot Snapshot, DomNode Dom)> ResolveAgainAsync(CdpHandle handle, CancellationToken cancellationToken) =>
        await driver.ResolveAsync(handle, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);

    /// <summary>A fresh snapshot after the dispatch with its own time limit; all <c>null</c> if not readable.</summary>
    private async Task<(CdpBrowser? Browser, PageSnapshot? Snapshot, DomNode? Dom)> ResolveAfterAsync(CdpHandle handle)
    {
        using var limit = new CancellationTokenSource(ReadTimeout);
        try
        {
            return await driver.ResolveAsync(handle, TimeSpan.Zero, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or ElementStaleException || CdpDriver.IsBrowserFailure(ex))
        {
            return (null, null, null);
        }
    }
}
