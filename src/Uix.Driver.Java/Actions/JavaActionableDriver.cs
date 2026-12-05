using Uix.Core.Actions;
using Uix.Core.Drivers;
using Uix.Platform.Windows;

namespace Uix.Driver.Java.Actions;

/// <summary>
/// The Java side of the action pipeline (S21b, SPEC-PHASE4 §5, §6.4): reads the target state for the waiter and for <c>dryRun</c>
/// (getters only, also in a read-only daemon) and chooses the semantic method. D2: the default action (<c>doAccessibleActions</c>)
/// can block the whole bridge behind a modal dialog, so it is marked as blocking – <c>auto</c> clicks Java by hardware if the
/// policy allows hardware, and never falls back to the blocking way silently.
/// </summary>
public sealed class JavaActionableDriver(JavaDriver driver) : IActionableDriver
{
    public const string DoAction = "java.doAction";
    public const string SetText = "java.setText";
    public const string Select = "java.select";
    public const string RequestFocus = "java.requestFocus";

    private static readonly HashSet<string> s_containers = new(StringComparer.Ordinal) { "list", "combo-box", "tree", "page-tab-list", "table" };

    public string Tech => JavaDriver.TechName;

    public async ValueTask<ActionTargetState> ReadStateAsync(INode node, ActionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var facts = await driver.ReadActionFactsAsync(Handle(node), cancellationToken).ConfigureAwait(false);
        return StateFor(facts, request);
    }

    /// <summary>The text of a Java text component for the recorder; password text is never read (CLAUDE.md invariant 19).</summary>
    public async ValueTask<FieldValue> ReadValueAsync(INode node, CancellationToken cancellationToken)
    {
        var handle = Handle(node);
        var facts = await driver.ReadActionFactsAsync(handle, cancellationToken).ConfigureAwait(false);
        if (JavaDriver.IsPasswordText(facts.Role))
        {
            return FieldValue.Secret;
        }

        return await driver.ReadTextAsync(handle, cancellationToken).ConfigureAwait(false) is { } text ? FieldValue.Of(text) : FieldValue.Unsupported;
    }

    public async ValueTask<bool> ReceivesEventsAsync(INode node, ActionTargetState state, ActionPoint point, ActionMode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        var target = Handle(node);
        var (_, root) = WindowProbe.ProcessIdsAt(point.X, point.Y);
        var expected = state.TopLevelWindow != 0 ? WindowProbe.ProcessIdOf((nint)state.TopLevelWindow) : state.ProcessId;
        if (root == 0 || root != expected)
        {
            return false;
        }

        // The Java hit test at the point must land on the element or inside it.
        var hit = await driver.FromPointAsync(point.X, point.Y, cancellationToken).ConfigureAwait(false);
        if (hit is null)
        {
            return false;
        }

        if (hit.Handle.Equals(target))
        {
            return true;
        }

        var path = await driver.GetPathAsync(hit.Handle, cancellationToken).ConfigureAwait(false);
        return path.Any(n => n.Handle.Equals(target));
    }

    /// <summary>Maps the facts to the driver-neutral state and the semantic method (pure, unit-tested).</summary>
    public static ActionTargetState StateFor(JavaActionFacts facts, ActionRequest request)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(request);
        var states = JavaVocabulary.States(facts.States);
        var editable = facts.HasText && states.Contains("editable");
        var focusable = states.Contains("focusable");
        var (method, mayBlock, unsupported) = SemanticFor(facts, request, states, editable, focusable);
        return new ActionTargetState
        {
            IsEnabled = states.Contains("enabled"),
            IsOffscreen = !states.Contains("showing") || facts.Bounds is not { IsEmpty: false },
            Bounds = facts.Bounds,
            IsEditable = editable,
            IsSensitive = JavaDriver.IsPasswordText(facts.Role),
            IsFocusable = focusable,
            HasFocus = states.Contains("focused"),
            ProcessId = facts.ProcessId,
            TopLevelWindow = facts.TopLevelWindow,
            SemanticMethod = method,
            SemanticMayBlock = mayBlock,
            HardwarePossible = HardwarePossible(request, states),
            CanScrollIntoView = false,
            UnsupportedDetail = unsupported,
        };
    }

    private static (string? Method, bool MayBlock, string? Unsupported) SemanticFor(
        JavaActionFacts facts, ActionRequest request, IReadOnlySet<string> states, bool editable, bool focusable)
    {
        switch (request.Kind)
        {
            case ActionKind.Click:
                if (!request.IsPlainClick)
                {
                    return (null, false, "(right, middle and double clicks, modifiers and offsets need hardware input)");
                }

                return facts.DefaultAction is not null ? (DoAction, true, null) : (null, false, "(the element has no Java action)");

            case ActionKind.Invoke:
                return facts.DefaultAction is not null ? (DoAction, true, null) : (null, false, "(the element has no Java action; try action.click)");

            case ActionKind.Type:
                if (!editable)
                {
                    return (null, false, "(the element is not an editable text element)");
                }

                if ((request.Text?.Length ?? 0) > JavaDriver.MaxSetText)
                {
                    return (null, false, $"(texts over {JavaDriver.MaxSetText} characters need hardware input)");
                }

                // Appending needs the current text; password text is never read.
                return !request.Replace && JavaDriver.IsPasswordText(facts.Role)
                    ? (null, false, "(appending to password text needs hardware input)")
                    : (SetText, false, null);

            case ActionKind.Select:
                if (request.SelectsItemOfContainer)
                {
                    return s_containers.Contains(facts.Role) && facts.HasSelection
                        ? (Select, false, null)
                        : (null, false, "(the element is not a list or combo box with a selection)");
                }

                return states.Contains("selectable")
                    ? (Select, false, null)
                    : (null, false, "(the element is not a selectable item; name an item with itemText/itemNth on its container)");

            case ActionKind.Focus:
                return focusable ? (RequestFocus, false, null) : (null, false, "(the element is not focusable)");

            default:
                return (null, false, null); // sendKeys: hardware only
        }
    }

    private static bool HardwarePossible(ActionRequest request, IReadOnlySet<string> states) => request.Kind switch
    {
        ActionKind.Click or ActionKind.SendKeys or ActionKind.Type => true,
        ActionKind.Select => !request.SelectsItemOfContainer && states.Contains("selectable"),
        _ => false,
    };

    internal static JavaHandle Handle(INode node) => node is JavaNode { Handle: { IsDriverRoot: false } handle }
        ? handle
        : throw new ArgumentException($"Not a Java element: {node?.Tech ?? "null"}.", nameof(node));
}
