using Uix.Core.Selectors;

namespace Uix.Core.Drivers;

/// <summary>
/// Roles and attribute keys a driver understands. The engine only uses it to canonicalise (formatter, key order) and to
/// compare roles/keys; the meaning (e.g. role → UIA ControlType) stays in the driver (CLAUDE.md invariant 2).
/// </summary>
public sealed class DriverVocabulary
{
    private readonly Dictionary<string, string> _roles;
    private readonly Dictionary<string, int> _keyOrder;
    private readonly HashSet<string> _interactive;

    /// <param name="roles">Known roles in their canonical spelling.</param>
    /// <param name="keys">Known attribute keys in canonical spelling and canonical order (formatter, generator priority).</param>
    /// <param name="caseInsensitive">Roles and keys compare case-insensitively; the canonical form of unknown ones is lower case.</param>
    /// <param name="namespaces">
    /// Key namespaces (SPEC-PHASE3 §4.3, e.g. <c>attr</c>): every key <c>ns.&lt;rest&gt;</c> of a declared namespace is known.
    /// Namespaced keys sort after the fixed keys, alphabetically.
    /// </param>
    /// <param name="interactiveRoles">
    /// Roles a user acts on (SPEC-PHASE5 §5.1: such elements get an <c>elementId</c> in snapshots and a mark in annotated
    /// screenshots). Open strings like all roles; the driver decides (invariant 2).
    /// </param>
    public DriverVocabulary(
        IEnumerable<string> roles, IEnumerable<string> keys, bool caseInsensitive, IEnumerable<string>? namespaces = null,
        IEnumerable<string>? interactiveRoles = null)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(keys);
        Namespaces = (namespaces ?? []).Select(n => caseInsensitive ? n.ToLowerInvariant() : n).Distinct().ToArray();
        CaseInsensitive = caseInsensitive;
        Comparer = caseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        _roles = new Dictionary<string, string>(Comparer);
        foreach (var role in roles)
        {
            _roles.TryAdd(role, role);
        }

        _interactive = new HashSet<string>(interactiveRoles ?? [], Comparer);
        Keys = keys.Distinct(Comparer).ToArray();
        _keyOrder = new Dictionary<string, int>(Comparer);
        for (var i = 0; i < Keys.Count; i++)
        {
            _keyOrder[Keys[i]] = i;
        }
    }

    public bool CaseInsensitive { get; }

    /// <summary>Declared key namespaces (e.g. <c>attr</c>); empty for drivers without free attributes (UIA).</summary>
    public IReadOnlyList<string> Namespaces { get; }

    /// <summary>Comparer for roles and keys.</summary>
    public StringComparer Comparer { get; }

    /// <summary>Known keys in canonical order.</summary>
    public IReadOnlyList<string> Keys { get; }

    public IEnumerable<string> Roles => _roles.Values;

    /// <summary>Whether elements of this role are interactive (snapshots, SPEC-PHASE5 §5.1).</summary>
    public bool IsInteractiveRole(string role) => _interactive.Contains(role);

    /// <summary>The interactive roles in canonical spelling.</summary>
    public IEnumerable<string> InteractiveRoles => _interactive;

    public bool IsKnownRole(string role) => role == Segment.AnyRole || _roles.ContainsKey(role);

    public bool IsKnownKey(string key) => _keyOrder.ContainsKey(key) || IsNamespacedKey(key);

    /// <summary><c>ns.&lt;rest&gt;</c> with a declared namespace and a non-empty rest.</summary>
    public bool IsNamespacedKey(string key)
    {
        var dot = key.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && dot < key.Length - 1 && Namespaces.Contains(key[..dot], Comparer);
    }

    public string CanonicalRole(string role) =>
        role == Segment.AnyRole ? role : _roles.TryGetValue(role, out var canonical) ? canonical : Normalize(role);

    public string CanonicalKey(string key) =>
        _keyOrder.TryGetValue(key, out var index) ? Keys[index] : Normalize(key);

    /// <summary>Position of a key in the canonical order; unknown keys sort after all known ones.</summary>
    public int KeyOrder(string key) => _keyOrder.TryGetValue(key, out var index) ? index : int.MaxValue;

    /// <summary>Standard semantic check: unknown role → warning, unknown key → error (SPEC §5.2).</summary>
    public IEnumerable<SelectorDiagnostic> Check(Segment segment, string tech)
    {
        ArgumentNullException.ThrowIfNull(segment);
        if (!IsKnownRole(segment.Role))
        {
            yield return SelectorDiagnostic.Warning(DiagnosticCodes.UnknownRole,
                $"Unknown {tech} role '{segment.Role}'; it will only match elements that report exactly this role.", segment.RoleSpan);
        }

        foreach (var filter in segment.Filters)
        {
            if (!IsKnownKey(filter.Key))
            {
                var known = string.Join(", ", Keys.Concat(Namespaces.Select(n => n + ".*")));
                yield return SelectorDiagnostic.Error(DiagnosticCodes.UnknownKey,
                    $"Unknown {tech} attribute '{filter.Key}'. Known: {known}.", filter.KeySpan);
            }
        }
    }

    private string Normalize(string value) => CaseInsensitive ? value.ToLowerInvariant() : value;
}
