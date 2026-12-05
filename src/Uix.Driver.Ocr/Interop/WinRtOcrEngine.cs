using System.Runtime.InteropServices;

namespace Uix.Driver.Ocr.Interop;

/// <summary>
/// <c>Windows.Media.Ocr</c> through the narrow ABI interop (SPEC-PHASE5 §4.1, P-O1). Must only be used on the OCR worker (a WinRT
/// MTA thread). Pixels go into a <c>Windows.Storage.Streams.Buffer</c> (<c>IBufferByteAccess</c>) and from there into a
/// <c>SoftwareBitmap</c> (<c>Bgra8</c>, alpha ignored); the asynchronous recognition is polled through <c>IAsyncInfo</c>. Every
/// reference is released before the call returns (<see cref="WinRtDiagnostics"/>).
/// </summary>
internal sealed unsafe class WinRtOcrEngine : IOcrEngine
{
    private const string BufferClass = "Windows.Storage.Streams.Buffer";
    private const string SoftwareBitmapClass = "Windows.Graphics.Imaging.SoftwareBitmap";

    private readonly WinRtRef<IOcrEngineCom> _engine;
    private readonly WinRtRef<IBufferFactory> _buffers;
    private readonly WinRtRef<ISoftwareBitmapStatics> _bitmaps;

    private WinRtOcrEngine(WinRtRef<IOcrEngineCom> engine, string language, int maxImageDimension)
    {
        _engine = engine;
        Language = language;
        MaxImageDimension = maxImageDimension;
        try
        {
            _buffers = WinRt.GetActivationFactory<IBufferFactory>(BufferClass, new Guid(WinRtIids.IBufferFactory));
            _bitmaps = WinRt.GetActivationFactory<ISoftwareBitmapStatics>(SoftwareBitmapClass, new Guid(WinRtIids.ISoftwareBitmapStatics));
        }
        catch
        {
            _buffers?.Dispose();
            engine.Dispose();
            throw;
        }
    }

    public string Language { get; }

    public int MaxImageDimension { get; }

    /// <summary>Creates the engine (<see cref="WinRtOcrEngineFactory.Create"/>).</summary>
    internal static WinRtOcrEngine Create(WinRtRef<IOcrEngineCom> engine, string language, int maxImageDimension) =>
        new(engine, language, maxImageDimension);

    public OcrEngineResult Recognize(OcrImage image, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Width < 1 || image.Height < 1 || image.Width > MaxImageDimension || image.Height > MaxImageDimension)
        {
            throw new ArgumentException($"Image size {image.Width}x{image.Height} is outside 1..{MaxImageDimension}.", nameof(image));
        }

        using var bitmap = CreateBitmap(image);
        var settled = true;
        try
        {
            using var result = RecognizeBitmap(bitmap, cancellationToken, ref settled);
            return ReadResult(result.Value);
        }
        finally
        {
            // SoftwareBitmap holds the pixel copy until it is closed (Dispose of the projection). A cancelled run that is still busy
            // may read it on the engine's own thread: then only our reference goes, the engine frees the bitmap with its own.
            if (settled)
            {
                bitmap.As<IClosable>("SoftwareBitmap").Close();
            }
        }
    }

    public void Dispose()
    {
        _bitmaps.Dispose();
        _buffers.Dispose();
        _engine.Dispose();
    }

    private WinRtRef<IInspectable> CreateBitmap(OcrImage image)
    {
        var size = checked((uint)(image.Width * image.Height * 4));
        WinRt.Check(_buffers.Value.Create(size, out var bufferPointer), "Buffer.Create");
        using var buffer = WinRt.Wrap<IBuffer>(bufferPointer, "Buffer");
        WinRt.Check(buffer.As<IBufferByteAccess>("Buffer").Buffer(out var bytes), "IBufferByteAccess.Buffer");
        Marshal.Copy(image.Bgra, 0, bytes, (int)size);
        WinRt.Check(buffer.Value.put_Length(size), "IBuffer.Length");
        using var source = WinRt.Argument(buffer, WinRtIids.IBuffer);
        WinRt.Check(
            _bitmaps.Value.CreateCopyFromBufferWithAlpha(
                source.Pointer, WinRtValues.BitmapPixelFormatBgra8, image.Width, image.Height, WinRtValues.BitmapAlphaModeIgnore, out var bitmap),
            "SoftwareBitmap.CreateCopyFromBuffer");
        return WinRt.Wrap<IInspectable>(bitmap, "SoftwareBitmap");
    }

    /// <param name="settled">Set to <c>false</c> if the run was cancelled and had not ended within the grace period.</param>
    private WinRtRef<IOcrResultCom> RecognizeBitmap(WinRtRef<IInspectable> bitmap, CancellationToken cancellationToken, ref bool settled)
    {
        nint operationPointer;
        using (var argument = WinRt.Argument(bitmap, WinRtIids.ISoftwareBitmap))
        {
            WinRt.Check(_engine.Value.RecognizeAsync(argument.Pointer, out operationPointer), "OcrEngine.RecognizeAsync");
        }

        using var operation = WinRt.Wrap<IAsyncOperationOfOcrResult>(operationPointer, "IAsyncOperation<OcrResult>");
        var info = operation.As<IAsyncInfo>("IAsyncOperation<OcrResult>");
        try
        {
            // Status polling (P-O1): a few spins for small images, then 1 ms sleeps; no completion handler, so no own CCW.
            var spins = 0;
            while (true)
            {
                WinRt.Check(info.get_Status(out var status), "IAsyncInfo.Status");
                if (status == WinRtValues.AsyncStatusCompleted)
                {
                    break;
                }

                if (status == WinRtValues.AsyncStatusError)
                {
                    WinRt.Check(info.get_ErrorCode(out var error), "IAsyncInfo.ErrorCode");
                    throw new WinRtException("OCR recognition failed", error);
                }

                if (status == WinRtValues.AsyncStatusCanceled)
                {
                    throw new OperationCanceledException("The OCR recognition was cancelled.");
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    _ = info.Cancel();
                    settled = WaitUntilSettled(info);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (++spins < 50)
                {
                    Thread.SpinWait(200);
                }
                else
                {
                    Thread.Sleep(1);
                }
            }

            WinRt.Check(operation.Value.GetResults(out var result), "IAsyncOperation<OcrResult>.GetResults");
            return WinRt.Wrap<IOcrResultCom>(result, "OcrResult");
        }
        finally
        {
            _ = info.Close();
        }
    }

    /// <summary>After <c>Cancel</c>: waits up to 1 s until the operation has left the state "started".</summary>
    private static bool WaitUntilSettled(IAsyncInfo info)
    {
        var deadline = Environment.TickCount64 + 1000;
        while (info.get_Status(out var status) >= 0 && status == WinRtValues.AsyncStatusStarted)
        {
            if (Environment.TickCount64 > deadline)
            {
                return false;
            }

            Thread.Sleep(1);
        }

        return true;
    }

    private static OcrEngineResult ReadResult(IOcrResultCom result)
    {
        WinRt.Check(result.get_Lines(out var linesPointer), "OcrResult.Lines");
        using var lines = WinRt.Wrap<IVectorViewOfOcrLine>(linesPointer, "IVectorView<OcrLine>");
        WinRt.Check(lines.Value.get_Size(out var lineCount), "IVectorView<OcrLine>.Size");
        var resultLines = new List<OcrEngineLine>((int)lineCount);
        for (uint i = 0; i < lineCount; i++)
        {
            WinRt.Check(lines.Value.GetAt(i, out var linePointer), "IVectorView<OcrLine>.GetAt");
            using var line = WinRt.Wrap<IOcrLineCom>(linePointer, "OcrLine");
            WinRt.Check(line.Value.get_Text(out var lineText), "OcrLine.Text");
            var text = WinRt.TakeString(lineText);
            WinRt.Check(line.Value.get_Words(out var wordsPointer), "OcrLine.Words");
            using var words = WinRt.Wrap<IVectorViewOfOcrWord>(wordsPointer, "IVectorView<OcrWord>");
            WinRt.Check(words.Value.get_Size(out var wordCount), "IVectorView<OcrWord>.Size");
            var resultWords = new List<OcrEngineWord>((int)wordCount);
            for (uint j = 0; j < wordCount; j++)
            {
                WinRt.Check(words.Value.GetAt(j, out var wordPointer), "IVectorView<OcrWord>.GetAt");
                using var word = WinRt.Wrap<IOcrWordCom>(wordPointer, "OcrWord");
                WinRt.Check(word.Value.get_BoundingRect(out var rect), "OcrWord.BoundingRect");
                WinRt.Check(word.Value.get_Text(out var wordText), "OcrWord.Text");
                resultWords.Add(new OcrEngineWord(WinRt.TakeString(wordText), rect.X, rect.Y, rect.Width, rect.Height));
            }

            resultLines.Add(new OcrEngineLine(text, resultWords));
        }

        return new OcrEngineResult(resultLines);
    }
}

/// <summary>Creates <see cref="WinRtOcrEngine"/>s (SPEC-PHASE5 §4.1): a configured language, else the profile languages, else the first installed one.</summary>
internal sealed class WinRtOcrEngineFactory : IOcrEngineFactory
{
    private const string OcrEngineClass = "Windows.Media.Ocr.OcrEngine";
    private const string LanguageClass = "Windows.Globalization.Language";

    public const string NoLanguageHint =
        "No OCR language is installed. Add one in Windows Settings → Time & language → Language & region → (language) → Language options → Optical character recognition.";

    public void InitializeThread() => WinRt.InitializeThread();

    public void UninitializeThread() => WinRt.UninitializeThread();

    public OcrEngineProbe Probe(string? language)
    {
        using var statics = Statics();
        var installed = InstalledLanguages(statics.Value);
        if (language is not null)
        {
            return IsSupported(statics.Value, language)
                ? new OcrEngineProbe(Canonical(language, installed), installed, null)
                : new OcrEngineProbe(null, installed,
                    $"The configured OCR language '{language}' is not installed (installed: {(installed.Count == 0 ? "none" : string.Join(", ", installed))}). {NoLanguageHint}");
        }

        using (var profile = TryCreate(statics.Value, null))
        {
            if (profile is not null)
            {
                return new OcrEngineProbe(LanguageOf(profile.Value), installed, null);
            }
        }

        return installed.Count > 0
            ? new OcrEngineProbe(installed[0], installed, null)
            : new OcrEngineProbe(null, installed, NoLanguageHint);
    }

    public IOcrEngine Create(string? language)
    {
        using var statics = Statics();
        WinRt.Check(statics.Value.get_MaxImageDimension(out var max), "OcrEngine.MaxImageDimension");
        var engine = TryCreate(statics.Value, language);
        if (engine is null && language is null && InstalledLanguages(statics.Value) is [var first, ..])
        {
            engine = TryCreate(statics.Value, first); // no profile language has OCR: the first installed one
        }

        if (engine is null)
        {
            throw new OcrUnavailableException(language is null ? NoLanguageHint : $"The OCR language '{language}' is not installed. {NoLanguageHint}");
        }

        try
        {
            return WinRtOcrEngine.Create(engine, LanguageOf(engine.Value), (int)max);
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    }

    private static WinRtRef<IOcrEngineStatics> Statics()
    {
        try
        {
            return WinRt.GetActivationFactory<IOcrEngineStatics>(OcrEngineClass, new Guid(WinRtIids.IOcrEngineStatics));
        }
        catch (WinRtException ex)
        {
            throw new OcrUnavailableException($"Windows OCR (Windows.Media.Ocr) is not available on this system: {ex.Message}", ex);
        }
    }

    private static WinRtRef<IOcrEngineCom>? TryCreate(IOcrEngineStatics statics, string? language)
    {
        nint engine;
        if (language is null)
        {
            WinRt.Check(statics.TryCreateFromUserProfileLanguages(out engine), "OcrEngine.TryCreateFromUserProfileLanguages");
        }
        else
        {
            using var lang = CreateLanguage(language);
            using var argument = WinRt.Argument(lang, WinRtIids.ILanguage);
            WinRt.Check(statics.TryCreateFromLanguage(argument.Pointer, out engine), "OcrEngine.TryCreateFromLanguage");
        }

        return engine == 0 ? null : WinRt.Wrap<IOcrEngineCom>(engine, "OcrEngine");
    }

    private static bool IsSupported(IOcrEngineStatics statics, string language)
    {
        using var lang = CreateLanguage(language);
        using var argument = WinRt.Argument(lang, WinRtIids.ILanguage);
        WinRt.Check(statics.IsLanguageSupported(argument.Pointer, out var supported), "OcrEngine.IsLanguageSupported");
        return supported != 0;
    }

    private static WinRtRef<ILanguage> CreateLanguage(string tag)
    {
        using var factory = WinRt.GetActivationFactory<ILanguageFactory>(LanguageClass, new Guid(WinRtIids.ILanguageFactory));
        var name = WinRt.CreateString(tag);
        try
        {
            var hr = factory.Value.CreateLanguage(name, out var language);
            if (hr < 0)
            {
                throw new OcrUnavailableException($"'{tag}' is not a valid BCP-47 language tag (HRESULT 0x{hr:X8}).");
            }

            return WinRt.Wrap<ILanguage>(language, "Language");
        }
        finally
        {
            WinRt.DeleteString(name);
        }
    }

    private static List<string> InstalledLanguages(IOcrEngineStatics statics)
    {
        WinRt.Check(statics.get_AvailableRecognizerLanguages(out var pointer), "OcrEngine.AvailableRecognizerLanguages");
        using var languages = WinRt.Wrap<IVectorViewOfLanguage>(pointer, "IVectorView<Language>");
        WinRt.Check(languages.Value.get_Size(out var count), "IVectorView<Language>.Size");
        var result = new List<string>((int)count);
        for (uint i = 0; i < count; i++)
        {
            WinRt.Check(languages.Value.GetAt(i, out var item), "IVectorView<Language>.GetAt");
            using var language = WinRt.Wrap<ILanguage>(item, "Language");
            WinRt.Check(language.Value.get_LanguageTag(out var tag), "Language.LanguageTag");
            result.Add(WinRt.TakeString(tag));
        }

        return result;
    }

    private static string LanguageOf(IOcrEngineCom engine)
    {
        WinRt.Check(engine.get_RecognizerLanguage(out var pointer), "OcrEngine.RecognizerLanguage");
        using var language = WinRt.Wrap<ILanguage>(pointer, "Language");
        WinRt.Check(language.Value.get_LanguageTag(out var tag), "Language.LanguageTag");
        return WinRt.TakeString(tag);
    }

    private static string Canonical(string language, IReadOnlyList<string> installed) =>
        installed.FirstOrDefault(i => string.Equals(i, language, StringComparison.OrdinalIgnoreCase)) ?? language;
}
