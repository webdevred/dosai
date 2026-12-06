#:property PublishAot=false

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

public static class Program
{
    private static readonly Dictionary<short, OperandType> OperandTypes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opCode => opCode.Value, opCode => opCode.OperandType);

    /// <summary>
    ///     Lists every call, callvirt and newobj in a built assembly with the sequence point it sits under, read from
    ///     its portable PDB. Arguments: the assembly, its PDB, and the directory the document paths are made relative to.
    /// </summary>
    public static void Main(string[] args)
    {
        using var peReader = new PEReader(File.OpenRead(args[0]));
        using var pdbProvider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(args[1]));
        var projectDirectory = Path.GetFullPath(args[2]);
        var metadata = peReader.GetMetadataReader();
        var pdb = pdbProvider.GetMetadataReader();
        var names = new NameProvider(metadata);
        var calls = 0;
        foreach (var methodHandle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(methodHandle);
            if (method.RelativeVirtualAddress == 0)
            {
                continue;
            }

            var points = pdb.GetMethodDebugInformation(methodHandle.ToDebugInformationHandle())
                .GetSequencePoints()
                .ToList();
            var body = peReader.GetMethodBody(method.RelativeVirtualAddress);
            foreach (var (offset, opCode, token) in MethodTokens(body.GetILReader()))
            {
                var point = points.LastOrDefault(candidate => candidate.Offset <= offset && !candidate.IsHidden);
                if (point.Document.IsNil)
                {
                    continue;
                }

                var document = pdb.GetString(pdb.GetDocument(point.Document).Name);
                var file = Path.GetRelativePath(projectDirectory, document);
                var (type, name, parameters) = names.Method(MetadataTokens.EntityHandle(token));
                calls++;
                Console.WriteLine(
                    $"{file}\t{point.StartLine}\t{point.StartColumn}\t{point.EndLine}\t{point.EndColumn}\t{opCode}\t{type}\t{name}\t{parameters}"
                );
            }
        }

        Console.Error.WriteLine($"il: {calls} call, callvirt and newobj instructions under a visible sequence point");
    }

    private static IEnumerable<(int Offset, string OpCode, int Token)> MethodTokens(BlobReader reader)
    {
        while (reader.RemainingBytes > 0)
        {
            var offset = reader.Offset;
            short value = reader.ReadByte();
            if (value == 0xFE)
            {
                value = (short)(0xFE00 | reader.ReadByte());
            }

            var operandType = OperandTypes[value];
            if (operandType == OperandType.InlineMethod)
            {
                var token = reader.ReadInt32();
                var name = value switch
                {
                    0x28 => "call",
                    0x6F => "callvirt",
                    0x73 => "newobj",
                    _ => null
                };
                if (name is not null)
                {
                    yield return (offset, name, token);
                }

                continue;
            }

            SkipOperand(ref reader, operandType);
        }
    }

    private static void SkipOperand(ref BlobReader reader, OperandType operandType)
    {
        switch (operandType)
        {
            case OperandType.InlineNone:
                break;
            case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar:
                reader.Offset += 1;
                break;
            case OperandType.InlineVar:
                reader.Offset += 2;
                break;
            case OperandType.InlineI8 or OperandType.InlineR:
                reader.Offset += 8;
                break;
            case OperandType.InlineSwitch:
                var count = reader.ReadInt32();
                reader.Offset += count * 4;
                break;
            default:
                reader.Offset += 4;
                break;
        }
    }

    private sealed class NameProvider : ISignatureTypeProvider<string, object?>
    {
        private readonly MetadataReader metadata;

        public NameProvider(MetadataReader metadata)
        {
            this.metadata = metadata;
        }

        public (string Type, string Name, int Parameters) Method(EntityHandle handle)
        {
            switch (handle.Kind)
            {
                case HandleKind.MethodDefinition:
                    var definition = metadata.GetMethodDefinition((MethodDefinitionHandle)handle);
                    var declaring = GetTypeFromDefinition(metadata, definition.GetDeclaringType(), 0);
                    return (declaring, metadata.GetString(definition.Name), definition.DecodeSignature(this, null).ParameterTypes.Length);
                case HandleKind.MemberReference:
                    var reference = metadata.GetMemberReference((MemberReferenceHandle)handle);
                    var parent = reference.Parent.Kind switch
                    {
                        HandleKind.TypeReference => GetTypeFromReference(metadata, (TypeReferenceHandle)reference.Parent, 0),
                        HandleKind.TypeDefinition => GetTypeFromDefinition(metadata, (TypeDefinitionHandle)reference.Parent, 0),
                        HandleKind.TypeSpecification => GetTypeFromSpecification(metadata, null, (TypeSpecificationHandle)reference.Parent, 0),
                        _ => "?"
                    };
                    return (parent, metadata.GetString(reference.Name), reference.DecodeMethodSignature(this, null).ParameterTypes.Length);
                case HandleKind.MethodSpecification:
                    return Method(metadata.GetMethodSpecification((MethodSpecificationHandle)handle).Method);
                default:
                    return ("?", "?", -1);
            }
        }

        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";

        public string GetByReferenceType(string elementType) => elementType + "&";

        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";

        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType;

        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;

        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;

        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;

        public string GetPinnedType(string elementType) => elementType;

        public string GetPointerType(string elementType) => elementType + "*";

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
            reader.GetString(reader.GetTypeDefinition(handle).Name).Split('`')[0];

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
            reader.GetString(reader.GetTypeReference(handle).Name).Split('`')[0];

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }
}
