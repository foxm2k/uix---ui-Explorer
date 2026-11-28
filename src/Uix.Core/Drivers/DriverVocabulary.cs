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

    /// <param name="roles">Known roles in their canonical spelling.</param>
    /// <param name="keys">Known attribute keys in canonical spelling and canonical order (formatter, generator priority).</param>
    /// <param name="caseInsensitive">Roles and keys compare case-insensitively; the canonical form of unknown ones is lower case.</param>
    public DriverVocabulary(IEnumerable<string> roles, IEnumerable<string> keys, bool caseInsensitive)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(keys);
        CaseInsensitive = caseInsensitive;
        Comparer = caseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        _roles = new Dictionary<string, string>(Comparer);
        foreach (var role in roles)
        {
            _roles.TryAdd(role, role);
        }

        Keys = keys.Distinct(Comparer).ToArray();
        _keyOrder = new Dictionary<string, int>(Comparer);
        for (var i = 0; i < Keys.Count; i++)
        {
            _keyOrder[Keys[i]] = i;
        }
    }

    public bool CaseInsensitive { get; }

    /// <summary>Comparer for roles and keys.</summary>
    public StringComparer Comparer { get; }

    /// <summary>Known keys in canonical order.</summary>
    public IReadOnlyList<string> Keys { get; }

    public IEnumerable<string> Roles => _roles.Values;

    public bool IsKnownRole(string role) => role == Segment.AnyRole || _roles.ContainsKey(role);

    public bool IsKnownKey(string key) => _keyOrder.ContainsKey(key);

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
                yield return SelectorDiagnostic.Error(DiagnosticCodes.UnknownKey,
                    $"Unknown {tech} attribute '{filter.Key}'. Known: {string.Join(", ", Keys)}.", filter.KeySpan);
            }
        }
    }

    private string Normalize(string value) => CaseInsensitive ? value.ToLowerInvariant() : value;
}
