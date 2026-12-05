using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Uix.Driver.Ocr.Interop;

namespace Uix.Driver.Ocr.Tests;

/// <summary>
/// The real <c>Windows.Media.Ocr</c> through the ABI interop, on rendered images (no screen, no window). Skipped without an OCR language.
/// The stress test proves that recognitions leave no WinRT reference, HSTRING, handle or memory behind (SPEC-PHASE5 §4.1).
/// </summary>
[Collection(WinRtCollection.Name)]
public sealed class WinRtOcrEngineTests
{
    [Fact]
    public async Task The_probe_names_the_language_and_the_installed_languages()
    {
        using var worker = Worker();
        var probe = await worker.RunAsync(_ => OcrEngines.Windows.Probe(null), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        if (probe.Language is null)
        {
            Assert.Contains("Optical character recognition", probe.Reason, StringComparison.Ordinal);
            Assert.Skip($"No OCR language installed: {probe.Reason}");
        }

        Assert.Contains(probe.Language, probe.Installed, StringComparer.OrdinalIgnoreCase);
        var missing = await worker.RunAsync(_ => OcrEngines.Windows.Probe("tlh-Piqd"), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Null(missing.Language);
        Assert.Contains("tlh-Piqd", missing.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rendered_words_are_recognised_with_their_rectangles()
    {
        using var worker = Worker();
        var engine = await CreateOrSkipAsync(worker);
        try
        {
            var (image, inks) = Render(["Rechnung", "Kunde", "Summe"], fontSize: 28);

            // 1x: the text is read; 2x (upscale "auto" for small hosts, P-O1): the rectangles are exact to a few pixels (AK-O2 basis).
            var plain = await worker.RunAsync(ct => engine.Recognize(image, ct), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(["Rechnung", "Kunde", "Summe"], plain.Lines.SelectMany(l => l.Words).Select(w => w.Text));
            var big = await worker.RunAsync(ct => engine.Recognize(OcrImaging.Upscale(image, 2), ct), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var words = OcrTiling.ToScreen(big, 2, 0, 0).SelectMany(l => l.Words).ToArray();
            foreach (var (text, ink) in inks)
            {
                var word = Assert.Single(words, w => w.Text == text);
                TestContext.Current.TestOutputHelper?.WriteLine($"{text}: ocr {word.Bounds} ink {ink}");
                Assert.InRange(word.Bounds.Left, ink.Left - 3, ink.Left + 3);
                Assert.InRange(word.Bounds.Top, ink.Top - 3, ink.Top + 3);
                Assert.InRange(word.Bounds.Right, ink.Right - 3, ink.Right + 3);
                Assert.InRange(word.Bounds.Bottom, ink.Bottom - 3, ink.Bottom + 3);
            }
        }
        finally
        {
            await worker.RunAsync(_ => { engine.Dispose(); return 0; }, TimeSpan.FromSeconds(5), CancellationToken.None);
        }
    }

    [Fact]
    public async Task Repeated_recognitions_leak_no_references_strings_handles_or_memory()
    {
        using var worker = Worker();
        var engine = await CreateOrSkipAsync(worker);
        var (image, _) = Render(["Speicher", "Leck", "Test"], fontSize: 24);
        try
        {
            async Task RunAsync(int count)
            {
                for (var i = 0; i < count; i++)
                {
                    await worker.RunAsync(ct => engine.Recognize(image, ct), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                }
            }

            await RunAsync(20); // warm-up: engine caches, thread-pool threads of the OCR runtime
            Collect();
            var handles = Process.GetCurrentProcess().HandleCount;
            var memory = Process.GetCurrentProcess().PrivateMemorySize64;
            var references = WinRtDiagnostics.LiveReferences;

            await RunAsync(200);
            Collect();
            using var process = Process.GetCurrentProcess();
            Assert.Equal(references, WinRtDiagnostics.LiveReferences); // only the engine's own three references remain
            Assert.Equal(0, WinRtDiagnostics.LiveStrings);
            Assert.InRange(process.HandleCount - handles, -50, 50);
            Assert.InRange(process.PrivateMemorySize64 - memory, long.MinValue, 64L * 1024 * 1024);
        }
        finally
        {
            await worker.RunAsync(_ => { engine.Dispose(); return 0; }, TimeSpan.FromSeconds(5), CancellationToken.None);
        }

        Assert.Equal(0, WinRtDiagnostics.LiveReferences);
    }

    [Fact]
    public async Task An_image_larger_than_the_engine_accepts_is_rejected_before_the_call()
    {
        using var worker = Worker();
        var engine = await CreateOrSkipAsync(worker);
        try
        {
            var big = new OcrImage(engine.MaxImageDimension + 1, 1, new byte[(engine.MaxImageDimension + 1) * 4]);
            await Assert.ThrowsAsync<ArgumentException>(() => worker.RunAsync(ct => engine.Recognize(big, ct), TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        }
        finally
        {
            await worker.RunAsync(_ => { engine.Dispose(); return 0; }, TimeSpan.FromSeconds(5), CancellationToken.None);
        }
    }

    internal static OcrWorker Worker() => new(OcrEngines.Windows.InitializeThread, OcrEngines.Windows.UninitializeThread, "Uix.Ocr.Test");

    internal static async Task<IOcrEngine> CreateOrSkipAsync(OcrWorker worker)
    {
        var probe = await worker.RunAsync(_ => OcrEngines.Windows.Probe(null), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        if (probe.Language is null)
        {
            Assert.Skip($"No OCR language installed: {probe.Reason}");
        }

        return await worker.RunAsync(_ => OcrEngines.Windows.Create(null), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    /// <summary>Black words on white, one per line; returns the image and the ink rectangle of each word.</summary>
    internal static (OcrImage Image, IReadOnlyList<(string Text, Rectangle Ink)> Inks) Render(IReadOnlyList<string> words, float fontSize)
    {
        const int width = 480;
        var lineHeight = (int)(fontSize * 2.2);
        var height = (lineHeight * words.Count) + 40;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var font = new Font("Segoe UI", fontSize, GraphicsUnit.Pixel))
        {
            graphics.Clear(Color.White);
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            for (var i = 0; i < words.Count; i++)
            {
                graphics.DrawString(words[i], font, Brushes.Black, 30, 20 + (i * lineHeight));
            }
        }

        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var bytes = new byte[width * height * 4];
        try
        {
            for (var row = 0; row < height; row++)
            {
                Marshal.Copy(data.Scan0 + (row * data.Stride), bytes, row * width * 4, width * 4);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        var image = new OcrImage(width, height, bytes);
        var inks = new List<(string, Rectangle)>();
        for (var i = 0; i < words.Count; i++)
        {
            inks.Add((words[i], InkIn(image, 20 + (i * lineHeight) - 4, lineHeight)));
        }

        return (image, inks);
    }

    /// <summary>Bounding box of the dark pixels in a horizontal band.</summary>
    internal static Rectangle InkIn(OcrImage image, int top, int height)
    {
        int left = int.MaxValue, right = -1, first = int.MaxValue, last = -1;
        for (var y = Math.Max(0, top); y < Math.Min(image.Height, top + height); y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                if (image.Bgra[((y * image.Width) + x) * 4 + 1] < 128)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    first = Math.Min(first, y);
                    last = Math.Max(last, y);
                }
            }
        }

        return right < 0 ? Rectangle.Empty : Rectangle.FromLTRB(left, first, right + 1, last + 1);
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}

/// <summary>Tests that measure process-wide WinRT counters run one after another.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WinRtCollection
{
    public const string Name = "WinRT";
}
