using System.Globalization;
using System.Text.Json;

namespace Uix.Driver.Ocr;

/// <summary>How recognised images are enlarged before the recognition (SPEC-PHASE5 §4.4).</summary>
public enum OcrUpscale
{
    /// <summary>2× for hosts up to <see cref="OcrOptions.AutoUpscaleMaxPixels"/>, else 1× (P-O1: small UI fonts read better).</summary>
    Auto,

    One,

    Two,
}

/// <summary>
/// Settings of the OCR driver (SPEC-PHASE5 §4.7). Configuration file: <c>%LOCALAPPDATA%\Uix\config.json</c>,
/// <c>{"drivers":{"ocr":{"enabled":true,"language":null,"upscale":"auto","cacheMs":500}}}</c>.
/// </summary>
public sealed record OcrOptions
{
    /// <summary>Hosts up to this many pixels are enlarged 2× with <see cref="OcrUpscale.Auto"/> (1 megapixel, P-O1).</summary>
    public const int AutoUpscaleMaxPixels = 1_000_000;

    /// <summary><c>false</c>: the driver is configured off (state <c>disabled</c>).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>BCP-47 tag (e.g. <c>de-DE</c>); <c>null</c> = the user profile languages, then the first installed OCR language.</summary>
    public string? Language { get; init; }

    public OcrUpscale Upscale { get; init; } = OcrUpscale.Auto;

    /// <summary>A recognition is reused for an unchanged host image (same pixels) up to this age (D6).</summary>
    public TimeSpan CacheMaxAge { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Time limit of one recognition run (→ <c>Timeout</c>).</summary>
    public TimeSpan RunTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Overlap of neighbouring tiles of an image larger than the engine accepts, in screen pixels.</summary>
    public int TileOverlap { get; init; } = 256;

    /// <summary>Configuration problems, for the daemon log.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static string DefaultConfigPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Uix", "config.json");

    /// <summary>The enlargement factor for a host area of <paramref name="width"/> × <paramref name="height"/> screen pixels.</summary>
    public int FactorFor(int width, int height) => Upscale switch
    {
        OcrUpscale.One => 1,
        OcrUpscale.Two => 2,
        _ => (long)width * height <= AutoUpscaleMaxPixels ? 2 : 1,
    };

    /// <summary>Loads <c>drivers.ocr</c> from the config file (if present); invalid values are reported and replaced by defaults.</summary>
    public static OcrOptions Load(string? configPath = null)
    {
        var path = configPath ?? DefaultConfigPath;
        if (!File.Exists(path))
        {
            return new OcrOptions();
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("drivers", out var drivers) || drivers.ValueKind != JsonValueKind.Object ||
                !drivers.TryGetProperty("ocr", out var ocr) || ocr.ValueKind != JsonValueKind.Object)
            {
                return new OcrOptions();
            }

            return Parse(ocr);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new OcrOptions { Warnings = [$"could not read {path}: {ex.Message}"] };
        }
    }

    /// <summary>Reads the <c>drivers.ocr</c> object.</summary>
    public static OcrOptions Parse(JsonElement ocr)
    {
        var warnings = new List<string>();
        var options = new OcrOptions();
        foreach (var property in ocr.EnumerateObject())
        {
            var value = property.Value;
            switch (property.Name)
            {
                case "enabled":
                    if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        options = options with { Enabled = value.GetBoolean() };
                    }
                    else
                    {
                        warnings.Add("drivers.ocr.enabled: expected true or false; using true");
                    }

                    break;
                case "language":
                    if (value.ValueKind == JsonValueKind.Null)
                    {
                        options = options with { Language = null };
                    }
                    else if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } tag && IsLanguageTag(tag))
                    {
                        options = options with { Language = tag };
                    }
                    else
                    {
                        warnings.Add("drivers.ocr.language: expected a BCP-47 tag such as \"de-DE\" or null; using the profile languages");
                    }

                    break;
                case "upscale":
                    if (ParseUpscale(value) is { } upscale)
                    {
                        options = options with { Upscale = upscale };
                    }
                    else
                    {
                        warnings.Add("drivers.ocr.upscale: expected \"auto\", 1 or 2; using \"auto\"");
                    }

                    break;
                case "cacheMs":
                    if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var ms) && ms is >= 0 and <= 60_000)
                    {
                        options = options with { CacheMaxAge = TimeSpan.FromMilliseconds(ms) };
                    }
                    else
                    {
                        warnings.Add("drivers.ocr.cacheMs: expected 0..60000; using 500");
                    }

                    break;
                default:
                    warnings.Add($"drivers.ocr.{property.Name}: unknown setting (known: enabled, language, upscale, cacheMs)");
                    break;
            }
        }

        return options with { Warnings = warnings };
    }

    private static OcrUpscale? ParseUpscale(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String when string.Equals(value.GetString(), "auto", StringComparison.OrdinalIgnoreCase) => OcrUpscale.Auto,
        JsonValueKind.String when value.GetString() is "1" => OcrUpscale.One,
        JsonValueKind.String when value.GetString() is "2" => OcrUpscale.Two,
        JsonValueKind.Number when value.TryGetInt32(out var n) && n == 1 => OcrUpscale.One,
        JsonValueKind.Number when value.TryGetInt32(out var n) && n == 2 => OcrUpscale.Two,
        _ => null,
    };

    private static bool IsLanguageTag(string tag)
    {
        try
        {
            return tag.Length <= 35 && tag.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && CultureInfo.GetCultureInfo(tag) is not null;
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
    }
}
