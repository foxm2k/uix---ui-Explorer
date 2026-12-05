using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using Uix.Driver.Ocr.Interop;

namespace Uix.Driver.Ocr.Tests;

/// <summary>
/// The hand-written WinRT ABI (D1) against the system metadata (<c>C:\Windows\System32\WinMetadata</c>): every IID, every vtable slot in
/// order, the enum values, and the IIDs of the parameterised interfaces against the public WinRT algorithm (UUID v5 over the signature).
/// A wrong slot would silently call another method.
/// </summary>
public sealed class WinRtInterfaceContractTests
{
    private static readonly string MetadataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WinMetadata");

    /// <summary>Our interface → WinRT type and the metadata method name of each of our slots (null = same name).</summary>
    public static TheoryData<string, string, string[]> Interfaces => new()
    {
        { nameof(IOcrEngineStatics), "Windows.Media.Ocr.IOcrEngineStatics", [] },
        { nameof(IOcrEngineCom), "Windows.Media.Ocr.IOcrEngine", [] },
        { nameof(IOcrResultCom), "Windows.Media.Ocr.IOcrResult", [] },
        { nameof(IOcrLineCom), "Windows.Media.Ocr.IOcrLine", [] },
        { nameof(IOcrWordCom), "Windows.Media.Ocr.IOcrWord", [] },
        { nameof(IAsyncInfo), "Windows.Foundation.IAsyncInfo", [] },
        { nameof(ILanguage), "Windows.Globalization.ILanguage", [] },
        { nameof(ILanguageFactory), "Windows.Globalization.ILanguageFactory", [] },
        { nameof(IBufferFactory), "Windows.Storage.Streams.IBufferFactory", [] },
        { nameof(IBuffer), "Windows.Storage.Streams.IBuffer", [] },
        { nameof(IClosable), "Windows.Foundation.IClosable", [] },
        { nameof(ISoftwareBitmapStatics), "Windows.Graphics.Imaging.ISoftwareBitmapStatics", ["Copy", "Convert", "Convert", "CreateCopyFromBuffer", "CreateCopyFromBuffer"] },
    };

    [Theory]
    [MemberData(nameof(Interfaces))]
    public void Interfaces_match_the_system_metadata(string ours, string winRtName, string[] names)
    {
        var type = OurType(ours);
        var metadata = Metadata.Find(winRtName);
        Assert.Equal(metadata.Guid, type.GUID);

        // Our declared slots (after IInspectable) must be a prefix of the metadata's vtable, in order.
        var slots = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(m => m.IsAbstract).OrderBy(m => m.MetadataToken).Select(m => m.Name).ToArray();
        Assert.True(slots.Length <= metadata.Methods.Count, $"{ours} declares more slots than {winRtName} has");
        for (var i = 0; i < slots.Length; i++)
        {
            var expected = names.Length > 0 ? names[i] : slots[i];
            Assert.Equal(metadata.Methods[i].Name, expected);
            if (names.Length == 0)
            {
                Assert.Equal(metadata.Methods[i].Parameters + 0, ParameterCount(type, slots[i]) - (metadata.Methods[i].HasReturn ? 1 : 0));
            }
        }
    }

    [Fact]
    public void The_generic_interfaces_have_the_metadata_iids()
    {
        Assert.Equal(Metadata.Find("Windows.Foundation.Collections.IVectorView`1").Guid, new Guid(WinRtIids.IVectorViewGeneric));
        Assert.Equal(Metadata.Find("Windows.Foundation.IAsyncOperation`1").Guid, new Guid(WinRtIids.IAsyncOperationGeneric));
        var vector = Metadata.Find("Windows.Foundation.Collections.IVectorView`1").Methods.Select(m => m.Name);
        Assert.Equal(["GetAt", "get_Size", "IndexOf", "GetMany"], vector);
        var operation = Metadata.Find("Windows.Foundation.IAsyncOperation`1").Methods.Select(m => m.Name);
        Assert.Equal(["put_Completed", "get_Completed", "GetResults"], operation);
        foreach (var ours in new[] { typeof(IVectorViewOfOcrLine), typeof(IVectorViewOfOcrWord), typeof(IVectorViewOfLanguage) })
        {
            Assert.Equal(vector, DeclaredSlots(ours));
        }

        Assert.Equal(operation, DeclaredSlots(typeof(IAsyncOperationOfOcrResult)));
    }

    [Fact]
    public void Parameterised_iids_follow_the_public_algorithm()
    {
        // Control value: IVectorView<String> is documented as 2f13c006-a03a-5f69-b090-75a43e33423e.
        Assert.Equal(new Guid("2f13c006-a03a-5f69-b090-75a43e33423e"), WinRtGuid.Parameterised(WinRtIids.IVectorViewGeneric, "string"));

        Assert.Equal(new Guid(WinRtIids.IVectorViewOfOcrLine), WinRtGuid.Parameterised(WinRtIids.IVectorViewGeneric, RuntimeClass("Windows.Media.Ocr.OcrLine")));
        Assert.Equal(new Guid(WinRtIids.IVectorViewOfOcrWord), WinRtGuid.Parameterised(WinRtIids.IVectorViewGeneric, RuntimeClass("Windows.Media.Ocr.OcrWord")));
        Assert.Equal(new Guid(WinRtIids.IVectorViewOfLanguage), WinRtGuid.Parameterised(WinRtIids.IVectorViewGeneric, RuntimeClass("Windows.Globalization.Language")));
        Assert.Equal(new Guid(WinRtIids.IAsyncOperationOfOcrResult), WinRtGuid.Parameterised(WinRtIids.IAsyncOperationGeneric, RuntimeClass("Windows.Media.Ocr.OcrResult")));
    }

    [Fact]
    public void Runtime_classes_have_the_default_interfaces_we_wrap()
    {
        Assert.Equal(new Guid(WinRtIids.IOcrEngine), Metadata.DefaultInterface("Windows.Media.Ocr.OcrEngine"));
        Assert.Equal(new Guid(WinRtIids.IOcrResult), Metadata.DefaultInterface("Windows.Media.Ocr.OcrResult"));
        Assert.Equal(new Guid(WinRtIids.IOcrLine), Metadata.DefaultInterface("Windows.Media.Ocr.OcrLine"));
        Assert.Equal(new Guid(WinRtIids.IOcrWord), Metadata.DefaultInterface("Windows.Media.Ocr.OcrWord"));
        Assert.Equal(new Guid(WinRtIids.ILanguage), Metadata.DefaultInterface("Windows.Globalization.Language"));
        Assert.Equal(new Guid(WinRtIids.IBuffer), Metadata.DefaultInterface("Windows.Storage.Streams.Buffer"));
        Assert.Equal(new Guid(WinRtIids.ISoftwareBitmap), Metadata.DefaultInterface("Windows.Graphics.Imaging.SoftwareBitmap"));
    }

    [Fact]
    public void Enum_values_match_the_metadata()
    {
        Assert.Equal(WinRtValues.BitmapPixelFormatBgra8, Metadata.EnumValue("Windows.Graphics.Imaging.BitmapPixelFormat", "Bgra8"));
        Assert.Equal(WinRtValues.BitmapAlphaModeIgnore, Metadata.EnumValue("Windows.Graphics.Imaging.BitmapAlphaMode", "Ignore"));
        Assert.Equal(WinRtValues.AsyncStatusStarted, Metadata.EnumValue("Windows.Foundation.AsyncStatus", "Started"));
        Assert.Equal(WinRtValues.AsyncStatusCompleted, Metadata.EnumValue("Windows.Foundation.AsyncStatus", "Completed"));
        Assert.Equal(WinRtValues.AsyncStatusCanceled, Metadata.EnumValue("Windows.Foundation.AsyncStatus", "Canceled"));
        Assert.Equal(WinRtValues.AsyncStatusError, Metadata.EnumValue("Windows.Foundation.AsyncStatus", "Error"));
    }

    [Fact]
    public void IBufferByteAccess_and_IInspectable_are_the_documented_com_interfaces()
    {
        Assert.Equal(new Guid("905a0fef-bc53-11df-8c49-001e4fc686da"), typeof(IBufferByteAccess).GUID);
        Assert.Equal(new Guid("af86e2e0-b12d-4c6a-9c5a-d7aa65101e90"), typeof(IInspectable).GUID);
        Assert.Equal(["GetIids", "GetRuntimeClassName", "GetTrustLevel"], DeclaredSlots(typeof(IInspectable)));
    }

    private static string RuntimeClass(string name) => $"rc({name};{{{Metadata.DefaultInterface(name):D}}})";

    private static Type OurType(string name) =>
        typeof(IOcrEngineStatics).Assembly.GetType($"Uix.Driver.Ocr.Interop.{name}", throwOnError: true)!;

    private static string[] DeclaredSlots(Type type) =>
        type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(m => m.IsAbstract).OrderBy(m => m.MetadataToken).Select(m => m.Name).ToArray();

    private static int ParameterCount(Type type, string method) =>
        type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Single(m => m.IsAbstract && m.Name == method).GetParameters().Length;

    /// <summary>WinRT GUIDs of parameterised types: UUID v5 (SHA-1) over the namespace 11f47ad5-… and the UTF-8 signature.</summary>
    internal static class WinRtGuid
    {
        private static readonly byte[] Namespace = [0x11, 0xf4, 0x7a, 0xd5, 0x7b, 0x73, 0x42, 0xc0, 0xab, 0xae, 0x87, 0x8b, 0x1e, 0x16, 0xad, 0xee];

        public static Guid Parameterised(string genericIid, string argumentSignature)
        {
            var signature = $"pinterface({{{new Guid(genericIid):D}}};{argumentSignature})";
            var data = Namespace.Concat(Encoding.UTF8.GetBytes(signature)).ToArray();
            var hash = SHA1.HashData(data);
            hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
            hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
            return new Guid(hash.AsSpan(0, 16), bigEndian: true);
        }
    }

    private sealed record MetadataMethod(string Name, int Parameters, bool HasReturn);

    private sealed record MetadataType(Guid Guid, IReadOnlyList<MetadataMethod> Methods);

    private static class Metadata
    {
        private static readonly Lazy<Dictionary<string, (string File, TypeDefinitionHandle Handle)>> Index = new(Build);

        public static MetadataType Find(string fullName) => Read(fullName, (md, type) =>
        {
            var guid = GuidOf(md, type);
            var methods = type.GetMethods().Select(h =>
            {
                var method = md.GetMethodDefinition(h);
                var parameters = method.GetParameters().Select(p => md.GetParameter(p)).Where(p => p.SequenceNumber > 0).Count();
                var signature = method.DecodeSignature(new VoidProvider(), null);
                return new MetadataMethod(md.GetString(method.Name), parameters, !signature.ReturnType);
            }).ToArray();
            return new MetadataType(guid, methods);
        });

        public static Guid DefaultInterface(string runtimeClass) => Read(runtimeClass, (md, type) =>
        {
            foreach (var handle in type.GetInterfaceImplementations())
            {
                var implementation = md.GetInterfaceImplementation(handle);
                var isDefault = implementation.GetCustomAttributes().Any(c => AttributeName(md, md.GetCustomAttribute(c)) == "DefaultAttribute");
                if (isDefault)
                {
                    var name = TypeName(md, implementation.Interface);
                    return Find(name).Guid;
                }
            }

            throw new InvalidOperationException($"{runtimeClass} has no default interface");
        });

        public static int EnumValue(string enumName, string member) => Read(enumName, (md, type) =>
        {
            foreach (var handle in type.GetFields())
            {
                var field = md.GetFieldDefinition(handle);
                if (md.GetString(field.Name) == member)
                {
                    return md.GetBlobReader(md.GetConstant(field.GetDefaultValue()).Value).ReadInt32();
                }
            }

            throw new InvalidOperationException($"{enumName}.{member} not found");
        });

        private static T Read<T>(string fullName, Func<MetadataReader, TypeDefinition, T> read)
        {
            Assert.True(Index.Value.TryGetValue(fullName, out var location), $"{fullName} is not in the system metadata");
            using var pe = new PEReader(File.OpenRead(location.File));
            var md = pe.GetMetadataReader();
            return read(md, md.GetTypeDefinition(location.Handle));
        }

        private static Dictionary<string, (string, TypeDefinitionHandle)> Build()
        {
            var index = new Dictionary<string, (string, TypeDefinitionHandle)>(StringComparer.Ordinal);
            foreach (var file in Directory.GetFiles(MetadataDirectory, "*.winmd"))
            {
                using var pe = new PEReader(File.OpenRead(file));
                var md = pe.GetMetadataReader();
                foreach (var handle in md.TypeDefinitions)
                {
                    var type = md.GetTypeDefinition(handle);
                    index.TryAdd($"{md.GetString(type.Namespace)}.{md.GetString(type.Name)}", (file, handle));
                }
            }

            return index;
        }

        private static Guid GuidOf(MetadataReader md, TypeDefinition type)
        {
            foreach (var handle in type.GetCustomAttributes())
            {
                var attribute = md.GetCustomAttribute(handle);
                if (AttributeName(md, attribute) == "GuidAttribute")
                {
                    var blob = md.GetBlobReader(attribute.Value);
                    blob.ReadUInt16();
                    return new Guid(blob.ReadUInt32(), blob.ReadUInt16(), blob.ReadUInt16(),
                        blob.ReadByte(), blob.ReadByte(), blob.ReadByte(), blob.ReadByte(), blob.ReadByte(), blob.ReadByte(), blob.ReadByte(), blob.ReadByte());
                }
            }

            throw new InvalidOperationException("no GuidAttribute");
        }

        private static string AttributeName(MetadataReader md, CustomAttribute attribute) =>
            attribute.Constructor.Kind == HandleKind.MemberReference
                ? TypeName(md, md.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent).Split('.')[^1]
                : md.GetString(md.GetTypeDefinition(md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()).Name);

        private static string TypeName(MetadataReader md, EntityHandle handle) => handle.Kind switch
        {
            HandleKind.TypeReference => $"{md.GetString(md.GetTypeReference((TypeReferenceHandle)handle).Namespace)}.{md.GetString(md.GetTypeReference((TypeReferenceHandle)handle).Name)}",
            HandleKind.TypeDefinition => $"{md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)handle).Namespace)}.{md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)handle).Name)}",
            _ => "?",
        };
    }

    /// <summary>Signature decoder that only tells whether a type is <c>void</c>.</summary>
    private sealed class VoidProvider : ISignatureTypeProvider<bool, object?>
    {
        public bool GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode == PrimitiveTypeCode.Void;

        public bool GetArrayType(bool elementType, ArrayShape shape) => false;

        public bool GetByReferenceType(bool elementType) => false;

        public bool GetFunctionPointerType(MethodSignature<bool> signature) => false;

        public bool GetGenericInstantiation(bool genericType, System.Collections.Immutable.ImmutableArray<bool> typeArguments) => false;

        public bool GetGenericMethodParameter(object? genericContext, int index) => false;

        public bool GetGenericTypeParameter(object? genericContext, int index) => false;

        public bool GetModifiedType(bool modifier, bool unmodifiedType, bool isRequired) => unmodifiedType;

        public bool GetPinnedType(bool elementType) => false;

        public bool GetPointerType(bool elementType) => false;

        public bool GetSZArrayType(bool elementType) => false;

        public bool GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => false;

        public bool GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => false;

        public bool GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => false;
    }
}
