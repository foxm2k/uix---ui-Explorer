namespace Uix.Core.Selectors.Model;

/// <summary>
/// One candidate attribute of a model segment (SPEC §5.6). Every available attribute of the element is listed, used or not,
/// so an attribute panel can switch it on/off and change operator and value without touching selector text.
/// </summary>
/// <param name="Volatile">Hint: the element's value looks generated (GUID, number, hash) and is avoided by the generator.</param>
/// <param name="Threshold">Only for <see cref="FilterOp.Fuzzy"/>: <c>null</c> = default 0.8 (ignored for other operators).</param>
public sealed record ModelAttribute(string Key, FilterOp Op, string Value, bool Included, bool CaseInsensitive = false, bool Volatile = false, double? Threshold = null);

/// <summary>One element of the ancestor chain (top-level → target).</summary>
/// <param name="Nth">Applied as <c>:nth(n)</c> when the segment is included.</param>
public sealed record ModelSegment(bool Included, string Tech, string Role, int? Nth, IReadOnlyList<ModelAttribute> Attributes)
{
    public ModelAttribute? Attribute(string key) => Attributes.FirstOrDefault(a => a.Key == key);

    public ModelSegment WithAttributes(Func<ModelAttribute, ModelAttribute> change) => this with { Attributes = Attributes.Select(change).ToArray() };
}

/// <summary>
/// The full Control-View chain of one element with the current selection. Text is produced only via
/// <see cref="SelectorModelBuilder"/>: <c>&gt;</c> between included neighbours, <c>&gt;&gt;</c> across excluded segments.
/// </summary>
public sealed record SelectorModel(IReadOnlyList<ModelSegment> Segments)
{
    public SelectorModel With(int index, Func<ModelSegment, ModelSegment> change) =>
        new(Segments.Select((s, i) => i == index ? change(s) : s).ToArray());

    /// <summary>Nothing selected; all attributes available.</summary>
    public SelectorModel Cleared() =>
        new(Segments.Select(s => s with { Included = false, Nth = null, Attributes = s.Attributes.Select(a => a with { Included = false }).ToArray() }).ToArray());
}
