// WinRT ABI declarations for Windows.Media.Ocr (S25, SPEC-PHASE5 §4.1, D1). IIDs and the vtable order of every interface come from
// the system metadata (C:\Windows\System32\WinMetadata\*.winmd); the IIDs of the parameterised interfaces are the WinRT UUID v5 of
// their signature. WinRtInterfaceContractTests checks both against the metadata and the public GUID algorithm. Every output is a
// raw pointer (out nint, one reference owned by the caller) or an HSTRING (out nint, owned by the caller); WinRtObjects wraps and
// releases them deterministically.
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Uix.Driver.Ocr.Interop;

/// <summary><c>Windows.Foundation.Rect</c> (four single-precision floats).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WinRtRect
{
    public float X;
    public float Y;
    public float Width;
    public float Height;
}

/// <summary>IInspectable: the three slots every WinRT interface has after IUnknown.</summary>
[GeneratedComInterface]
[Guid("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90")]
internal partial interface IInspectable
{
    [PreserveSig] int GetIids(out uint count, out nint iids);

    [PreserveSig] int GetRuntimeClassName(out nint className);

    [PreserveSig] int GetTrustLevel(out int trustLevel);
}

/// <summary><c>Windows.Media.Ocr.IOcrEngineStatics</c> (activation factory of <c>OcrEngine</c>).</summary>
[GeneratedComInterface]
[Guid(WinRtIids.IOcrEngineStatics)]
internal partial interface IOcrEngineStatics : IInspectable
{
    [PreserveSig] int get_MaxImageDimension(out uint value);

    /// <returns><c>IVectorView&lt;Language&gt;</c>.</returns>
    [PreserveSig] int get_AvailableRecognizerLanguages(out nint value);

    [PreserveSig] int IsLanguageSupported(nint language, out byte result);

    [PreserveSig] int TryCreateFromLanguage(nint language, out nint engine);

    [PreserveSig] int TryCreateFromUserProfileLanguages(out nint engine);
}

/// <summary><c>Windows.Media.Ocr.IOcrEngine</c> (default interface of <c>OcrEngine</c>).</summary>
[GeneratedComInterface]
[Guid(WinRtIids.IOcrEngine)]
internal partial interface IOcrEngineCom : IInspectable
{
    /// <returns><c>IAsyncOperation&lt;OcrResult&gt;</c>.</returns>
    [PreserveSig] int RecognizeAsync(nint bitmap, out nint operation);

    [PreserveSig] int get_RecognizerLanguage(out nint language);
}

/// <summary><c>Windows.Media.Ocr.IOcrResult</c>.</summary>
[GeneratedComInterface]
[Guid(WinRtIids.IOcrResult)]
internal partial interface IOcrResultCom : IInspectable
{
    /// <returns><c>IVectorView&lt;OcrLine&gt;</c>.</returns>
    [PreserveSig] int get_Lines(out nint value);

    /// <returns><c>IReference&lt;double&gt;</c> or null.</returns>
    [PreserveSig] int get_TextAngle(out nint value);

    [PreserveSig] int get_Text(out nint value);
}

/// <summary><c>Windows.Media.Ocr.IOcrLine</c>.</summary>
[GeneratedComInterface]
[Guid(WinRtIids.IOcrLine)]
internal partial interface IOcrLineCom : IInspectable
{
    /// <returns><c>IVectorView&lt;OcrWord&gt;</c>.</returns>
    [PreserveSig] int get_Words(out nint value);

    [PreserveSig] int get_Text(out nint value);
}

/// <summary><c>Windows.Media.Ocr.IOcrWord</c>.</summary>
[GeneratedComInterface]
[Guid(WinRtIids.IOcrWord)]
internal partial interface IOcrWordCom : IInspectable
{
    [PreserveSig] int get_BoundingRect(out WinRtRect value);

    [PreserveSig] int get_Text(out nint value);
}

// Windows.Foundation.Collections.IVectorView<T> with a reference type T: each instance has its own IID, the slots are the same.
[GeneratedComInterface]
[Guid(WinRtIids.IVectorViewOfOcrLine)]
internal partial interface IVectorViewOfOcrLine : IInspectable
{
    [PreserveSig] int GetAt(uint index, out nint item);

    [PreserveSig] int get_Size(out uint size);

    [PreserveSig] int IndexOf(nint value, out uint index, out byte found);

    [PreserveSig] int GetMany(uint startIndex, uint capacity, nint items, out uint actual);
}

[GeneratedComInterface]
[Guid(WinRtIids.IVectorViewOfOcrWord)]
internal partial interface IVectorViewOfOcrWord : IInspectable
{
    [PreserveSig] int GetAt(uint index, out nint item);

    [PreserveSig] int get_Size(out uint size);

    [PreserveSig] int IndexOf(nint value, out uint index, out byte found);

    [PreserveSig] int GetMany(uint startIndex, uint capacity, nint items, out uint actual);
}

[GeneratedComInterface]
[Guid(WinRtIids.IVectorViewOfLanguage)]
internal partial interface IVectorViewOfLanguage : IInspectable
{
    [PreserveSig] int GetAt(uint index, out nint item);

    [PreserveSig] int get_Size(out uint size);

    [PreserveSig] int IndexOf(nint value, out uint index, out byte found);

    [PreserveSig] int GetMany(uint startIndex, uint capacity, nint items, out uint actual);
}

/// <summary><c>Windows.Foundation.IAsyncInfo</c> (status polling instead of a completion handler: no own CCW needed, P-O1).</summary>
[GeneratedComInterface]
[Guid(WinRtIids.IAsyncInfo)]
internal partial interface IAsyncInfo : IInspectable
{
    [PreserveSig] int get_Id(out uint id);

    /// <summary><c>AsyncStatus</c>: 0 started, 1 completed, 2 canceled, 3 error.</summary>
    [PreserveSig] int get_Status(out int status);

    [PreserveSig] int get_ErrorCode(out int hresult);

    [PreserveSig] int Cancel();

    [PreserveSig] int Close();
}

/// <summary><c>Windows.Foundation.IAsyncOperation&lt;OcrResult&gt;</c>.</summary>
[GeneratedComInterface]
[Guid(WinRtIids.IAsyncOperationOfOcrResult)]
internal partial interface IAsyncOperationOfOcrResult : IInspectable
{
    [PreserveSig] int put_Completed(nint handler);

    [PreserveSig] int get_Completed(out nint handler);

    [PreserveSig] int GetResults(out nint result);
}

/// <summary><c>Windows.Globalization.ILanguage</c> (default interface of <c>Language</c>).</summary>
[GeneratedComInterface]
[Guid(WinRtIids.ILanguage)]
internal partial interface ILanguage : IInspectable
{
    [PreserveSig] int get_LanguageTag(out nint value);

    [PreserveSig] int get_DisplayName(out nint value);

    [PreserveSig] int get_NativeName(out nint value);

    [PreserveSig] int get_Script(out nint value);
}

/// <summary><c>Windows.Globalization.ILanguageFactory</c>.</summary>
[GeneratedComInterface]
[Guid(WinRtIids.ILanguageFactory)]
internal partial interface ILanguageFactory : IInspectable
{
    [PreserveSig] int CreateLanguage(nint languageTag, out nint language);
}

/// <summary><c>Windows.Storage.Streams.IBufferFactory</c> (activation factory of <c>Buffer</c>).</summary>
[GeneratedComInterface]
[Guid(WinRtIids.IBufferFactory)]
internal partial interface IBufferFactory : IInspectable
{
    [PreserveSig] int Create(uint capacity, out nint buffer);
}

/// <summary><c>Windows.Storage.Streams.IBuffer</c>.</summary>
[GeneratedComInterface]
[Guid(WinRtIids.IBuffer)]
internal partial interface IBuffer : IInspectable
{
    [PreserveSig] int get_Capacity(out uint value);

    [PreserveSig] int get_Length(out uint value);

    [PreserveSig] int put_Length(uint value);
}

/// <summary>Classic COM interface (robuffer.h) that exposes the bytes of an <c>IBuffer</c>; IUnknown-based, not IInspectable.</summary>
[GeneratedComInterface]
[Guid(WinRtIids.IBufferByteAccess)]
internal partial interface IBufferByteAccess
{
    [PreserveSig] int Buffer(out nint value);
}

/// <summary><c>Windows.Graphics.Imaging.ISoftwareBitmapStatics</c>; only the slots up to the one Uix calls.</summary>
[GeneratedComInterface]
[Guid(WinRtIids.ISoftwareBitmapStatics)]
internal partial interface ISoftwareBitmapStatics : IInspectable
{
    [PreserveSig] int Copy(nint source, out nint value);

    [PreserveSig] int Convert(nint source, int format, out nint value);

    [PreserveSig] int ConvertWithAlpha(nint source, int format, int alpha, out nint value);

    [PreserveSig] int CreateCopyFromBuffer(nint source, int format, int width, int height, out nint value);

    [PreserveSig] int CreateCopyFromBufferWithAlpha(nint source, int format, int width, int height, int alpha, out nint value);
}

/// <summary><c>Windows.Foundation.IClosable</c> (the <c>Dispose</c> of <c>SoftwareBitmap</c>).</summary>
[GeneratedComInterface]
[Guid(WinRtIids.IClosable)]
internal partial interface IClosable : IInspectable
{
    [PreserveSig] int Close();
}

/// <summary>Interface IDs (strings for the attributes; <c>WinRtInterfaceContractTests</c> checks them against the metadata).</summary>
internal static class WinRtIids
{
    public const string IOcrEngineStatics = "5BFFA85A-3384-3540-9940-699120D428A8";
    public const string IOcrEngine = "5A14BC41-5B76-3140-B680-8825562683AC";
    public const string IOcrResult = "9BD235B2-175B-3D6A-92E2-388C206E2F63";
    public const string IOcrLine = "0043A16F-E31F-3A24-899C-D444BD088124";
    public const string IOcrWord = "3C2A477A-5CD9-3525-BA2A-23D1E0A68A1D";
    public const string IAsyncInfo = "00000036-0000-0000-C000-000000000046";
    public const string ILanguage = "EA79A752-F7C2-4265-B1BD-C4DEC4E4F080";
    public const string ILanguageFactory = "9B0252AC-0C27-44F8-B792-9793FB66C63E";
    public const string IBufferFactory = "71AF914D-C10F-484B-BC50-14BC623B3A27";
    public const string IBuffer = "905A0FE0-BC53-11DF-8C49-001E4FC686DA";
    public const string IBufferByteAccess = "905A0FEF-BC53-11DF-8C49-001E4FC686DA";
    public const string ISoftwareBitmap = "689E0708-7EEF-483F-963F-DA938818E073";
    public const string ISoftwareBitmapStatics = "DF0385DB-672F-4A9D-806E-C2442F343E86";
    public const string IClosable = "30D5A829-7FA4-4026-83BB-D75BAE4EA99E";

    /// <summary><c>IVectorView&lt;OcrLine&gt;</c> = UUID v5 of <c>pinterface({bbe1fa4c-…};rc(Windows.Media.Ocr.OcrLine;{0043a16f-…}))</c>.</summary>
    public const string IVectorViewOfOcrLine = "60C76EAC-8875-5DDB-A19B-65A3936279EA";

    public const string IVectorViewOfOcrWord = "805A60C7-DF4F-527C-86B2-E29E439A83D2";
    public const string IVectorViewOfLanguage = "144B0F3D-2D59-5DD2-B012-908EC3E06435";

    /// <summary><c>IAsyncOperation&lt;OcrResult&gt;</c>.</summary>
    public const string IAsyncOperationOfOcrResult = "C7D7118E-AE36-59C0-AC76-7BADEE711C8B";

    /// <summary>Generic IIDs (<c>IVectorView`1</c>, <c>IAsyncOperation`1</c>) for the signatures.</summary>
    public const string IVectorViewGeneric = "BBE1FA4C-B0E3-4583-BAEF-1F1B2E483E56";

    public const string IAsyncOperationGeneric = "9FC2B0BB-E446-44E2-AA61-9CAB8F636AF2";
}

/// <summary>WinRT enum values used by Uix (from the metadata, checked by the contract test).</summary>
internal static class WinRtValues
{
    public const int BitmapPixelFormatBgra8 = 87;
    public const int BitmapAlphaModeIgnore = 2;
    public const int AsyncStatusStarted = 0;
    public const int AsyncStatusCompleted = 1;
    public const int AsyncStatusCanceled = 2;
    public const int AsyncStatusError = 3;
}
