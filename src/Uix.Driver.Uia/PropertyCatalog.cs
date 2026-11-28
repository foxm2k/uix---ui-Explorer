using System.Drawing;
using System.Globalization;
using System.Reflection;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Identifiers;

namespace Uix.Driver.Uia;

/// <summary>
/// All UIA properties FlaUI knows (element properties plus pattern properties such as <c>Value.Value</c>) and all
/// control patterns, collected once per worker from FlaUI's public property/pattern libraries.
/// </summary>
internal sealed class PropertyCatalog
{
    private const int MaxValueLength = 4096;

    private PropertyCatalog(IReadOnlyList<Entry> properties, IReadOnlyList<PatternId> patterns)
    {
        Properties = properties;
        Patterns = patterns;
    }

    /// <summary>Element properties first (alphabetical), then pattern properties (alphabetical).</summary>
    public IReadOnlyList<Entry> Properties { get; }

    public IReadOnlyList<PatternId> Patterns { get; }

    public static PropertyCatalog Create(AutomationBase automation)
    {
        var library = automation.PropertyLibrary;
        var seen = new HashSet<int>();
        var element = new List<Entry>();
        var pattern = new List<Entry>();

        foreach (var group in typeof(IPropertyLibrary).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (group.Name == nameof(IPropertyLibrary.PatternAvailability) || group.GetValue(library) is not { } ids)
            {
                continue; // pattern availability is reported as the pattern list, not as properties
            }

            var isElement = group.Name == nameof(IPropertyLibrary.Element);
            var typed = isElement ? typeof(FrameworkAutomationElementBase.IProperties) : PatternInterface(group.Name);
            foreach (var property in group.PropertyType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.PropertyType != typeof(PropertyId) || property.GetValue(ids) is not PropertyId id ||
                    id == PropertyId.NotSupportedByFramework || !seen.Add(id.Id))
                {
                    continue;
                }

                var name = isElement ? property.Name : $"{group.Name}.{property.Name}";
                (isElement ? element : pattern).Add(new Entry(id, name, EnumTypeOf(typed, property.Name)));
            }
        }

        element.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        pattern.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        var patterns = automation.PatternLibrary.AllForCurrentFramework
            .Where(p => p != PatternId.NotSupportedByFramework && p.AvailabilityProperty is { } a && a != PropertyId.NotSupportedByFramework)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToArray();
        return new PropertyCatalog([.. element, .. pattern], patterns);
    }

    /// <summary>
    /// Formats a property value for display; <c>null</c> = skip. Cached values of pattern properties arrive as raw
    /// integers (FlaUI converts only when read through the typed pattern API), so enums are converted here.
    /// </summary>
    public static UiaProperty? Format(Entry entry, object? value) =>
        Format(entry.Name, entry.EnumType is { } enumType && value is int raw ? Enum.ToObject(enumType, raw) : value);

    /// <summary>Formats a (converted) property value for display; <c>null</c> = skip (not supported).</summary>
    public static UiaProperty? Format(string name, object? value) => value switch
    {
        null => null,
        string s => new UiaProperty(name, s.Length == 0 ? null : Truncate(s), UiaValueKind.String),
        bool b => new UiaProperty(name, b ? "true" : "false", UiaValueKind.Bool),
        int or long or short or uint or ushort or byte => new UiaProperty(name, Convert.ToString(value, CultureInfo.InvariantCulture), UiaValueKind.Int),
        double d => new UiaProperty(name, d.ToString("R", CultureInfo.InvariantCulture), UiaValueKind.Double),
        float f => new UiaProperty(name, f.ToString("R", CultureInfo.InvariantCulture), UiaValueKind.Double),
        Rectangle r => new UiaProperty(name, r.IsEmpty ? null : $"{r.X},{r.Y},{r.Width},{r.Height}", UiaValueKind.Rect),
        ControlType ct => new UiaProperty(name, UiaRoles.FromControlType(ct), UiaValueKind.Enum),
        Enum e => new UiaProperty(name, e.ToString(), UiaValueKind.Enum),
        Point p => new UiaProperty(name, $"{p.X},{p.Y}", UiaValueKind.Other),
        int[] ints => new UiaProperty(name, ints.Length == 0 ? null : string.Join(name == "RuntimeId" ? "." : ",", ints), UiaValueKind.Other),
        double[] doubles => new UiaProperty(name, doubles.Length == 0 ? null : string.Join(",", doubles.Select(x => x.ToString("R", CultureInfo.InvariantCulture))), UiaValueKind.Other),
        string[] strings => new UiaProperty(name, strings.Length == 0 ? null : Truncate(string.Join(", ", strings)), UiaValueKind.Other),
        AutomationElement el => new UiaProperty(name, DescribeElement(el), UiaValueKind.Other),
        AutomationElement[] els => new UiaProperty(name, els.Length == 0 ? null : $"[{els.Length} element(s)]", UiaValueKind.Other),
        Array array => new UiaProperty(name, array.Length == 0 ? null : $"[{array.Length} item(s)]", UiaValueKind.Other),
        _ => new UiaProperty(name, Truncate(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty), UiaValueKind.Other),
    };

    private static string DescribeElement(AutomationElement element)
    {
        try
        {
            // Referenced elements are not part of the active cache request: read them live.
            using var live = CacheRequest.ForceNoCache();
            var role = UiaRoles.FromControlType(element.Properties.ControlType.ValueOrDefault);
            var label = element.Properties.Name.ValueOrDefault;
            return string.IsNullOrEmpty(label) ? role : $"{role} \"{label}\"";
        }
        catch (Exception)
        {
            return "element";
        }
    }

    /// <summary><c>FlaUI.Core.Patterns.I{Group}Pattern</c>, which declares the typed properties of a pattern.</summary>
    private static Type? PatternInterface(string group) =>
        typeof(IPropertyLibrary).Assembly.GetType($"FlaUI.Core.Patterns.I{group}Pattern");

    /// <summary>Enum type <c>T</c> of a typed <c>AutomationProperty&lt;T&gt;</c> (or <c>T?</c>), if any.</summary>
    private static Type? EnumTypeOf(Type? typedInterface, string propertyName)
    {
        var type = typedInterface?.GetProperty(propertyName)?.PropertyType;
        if (type is not { IsGenericType: true } || type.GetGenericTypeDefinition() != typeof(AutomationProperty<>))
        {
            return null;
        }

        var valueType = type.GetGenericArguments()[0];
        valueType = Nullable.GetUnderlyingType(valueType) ?? valueType;
        return valueType.IsEnum ? valueType : null;
    }

    private static string Truncate(string value) => value.Length <= MaxValueLength ? value : value[..(MaxValueLength - 1)] + "…";

    /// <param name="Name">Display name; pattern properties are prefixed with the pattern (e.g. <c>Toggle.ToggleState</c>).</param>
    /// <param name="EnumType">Enum the raw value maps to (e.g. <c>ToggleState</c>), if any.</param>
    internal sealed record Entry(PropertyId Id, string Name, Type? EnumType = null);
}
