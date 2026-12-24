// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Cosmos.Kernel.SystemCall.SourceGenerator;

/// <summary>Emits syscall adapters, registration, and C ABI declarations for a C# compilation.</summary>
[Generator(LanguageNames.CSharp)]
public sealed class SyscallGenerator : IIncrementalGenerator
{
    internal const string SystemCallNamespace = "Cosmos.Kernel.SystemCall";
    private const string AttributeName = SystemCallNamespace + ".SystemCallAttribute";
    private const string ExportKey = SystemCallNamespace + ".Abi.v1";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var methods = context.SyntaxProvider.ForAttributeWithMetadataName(
            AttributeName,
            static (node, _) => node is MethodDeclarationSyntax or LocalFunctionStatementSyntax,
            static (match, _) => ((IMethodSymbol)match.TargetSymbol, match.Attributes[0]));
        context.RegisterSourceOutput(context.CompilationProvider.Combine(methods.Collect()),
            static (output, input) => Generate(output, input.Left, input.Right));
    }

    private static void Generate(SourceProductionContext output, Compilation compilation,
        ImmutableArray<(IMethodSymbol Method, AttributeData Attribute)> candidates)
    {
        if (compilation.GetTypeByMetadataName(AttributeName) is null)
        {
            return;
        }

        var contextType = compilation.GetTypeByMetadataName(SystemCallNamespace + ".SyscallContext");
        var pointerType = compilation.GetTypeByMetadataName(SystemCallNamespace + ".UserPointer`1");
        var memoryType = compilation.GetTypeByMetadataName(SystemCallNamespace + ".UserMemory`1");
        var numberType = compilation.GetTypeByMetadataName(SystemCallNamespace + ".SyscallNumbers");
        if (numberType?.GetMembers("FirstExtension").FirstOrDefault() is not IFieldSymbol { ConstantValue: ulong firstExtension })
        {
            return;
        }

        bool isCommon = compilation.AssemblyName == SystemCallNamespace + ".Common";
        var calls = new List<Call>(candidates.Length);
        foreach (var (method, attribute) in candidates)
        {
            output.CancellationToken.ThrowIfCancellationRequested();
            if (attribute.ConstructorArguments.FirstOrDefault().Value is not ulong number)
            {
                continue;
            }

            var location = attribute.ApplicationSyntaxReference?.GetSyntax(output.CancellationToken).GetLocation()
                ?? method.Locations.FirstOrDefault();
            if (number < firstExtension && (!isCommon ||
                method.ContainingType.ToDisplayString() != SystemCallNamespace + ".Common.CommonSyscalls"))
            {
                Report(output, DiagnosticDescriptors.ReservedNumber, location, Number(number), Number(firstExtension));
                continue;
            }

            if (!IsSupportedMethod(method))
            {
                Report(output, DiagnosticDescriptors.InvalidMethod, location, method.Name);
                continue;
            }

            string name = attribute.ConstructorArguments.ElementAtOrDefault(1).Value as string ?? ToSnakeCase(method.Name);
            if (!IsCName(name))
            {
                Report(output, DiagnosticDescriptors.InvalidName, location, name);
                continue;
            }

            var parameters = new List<Parameter>();
            int register = 0;
            bool valid = true;
            foreach (var parameter in method.Parameters)
            {
                var type = parameter.Type;
                if (parameter.Ordinal == 0 && SymbolEqualityComparer.Default.Equals(type, contextType))
                {
                    parameters.Add(new(ParameterKind.Context, "", "", register));
                    continue;
                }

                if (type is INamedTypeSymbol { IsGenericType: true } wrapper &&
                    wrapper.TypeArguments.Length == 1 && wrapper.TypeArguments[0].IsUnmanagedType)
                {
                    string element = wrapper.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    if (SymbolEqualityComparer.Default.Equals(wrapper.OriginalDefinition, pointerType))
                    {
                        parameters.Add(new(ParameterKind.Pointer, element, "const void *", register++));
                        continue;
                    }

                    if (SymbolEqualityComparer.Default.Equals(wrapper.OriginalDefinition, memoryType))
                    {
                        parameters.Add(new(ParameterKind.Memory, element, "const void *", register));
                        register += 2;
                        continue;
                    }
                }

                string? cType = CTypeFor(type);
                if (cType is null)
                {
                    Report(output, DiagnosticDescriptors.UnsupportedType, parameter.Locations.FirstOrDefault(),
                        method.Name, type.ToDisplayString(), $"parameter '{parameter.Name}'");
                    valid = false;
                    continue;
                }

                parameters.Add(new(ParameterKind.Scalar, type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    cType, register++));
            }

            if (register > 6)
            {
                Report(output, DiagnosticDescriptors.TooManyArguments, location, method.Name, register);
                valid = false;
            }

            string? result = method.ReturnsVoid ? "void" : CTypeFor(method.ReturnType);
            if (result is null)
            {
                Report(output, DiagnosticDescriptors.UnsupportedType, location,
                    method.Name, method.ReturnType.ToDisplayString(), "the return value");
                valid = false;
            }

            if (valid)
            {
                var types = new List<string>();
                foreach (var parameter in parameters.Where(p => p.Kind != ParameterKind.Context))
                {
                    types.Add(parameter.CType);
                    if (parameter.Kind == ParameterKind.Memory)
                    {
                        types.Add("uint64_t");
                    }
                }

                calls.Add(new(new(number, name, types.ToArray()), method, location, parameters,
                    result is "uint64_t" or "uintptr_t"));
            }
        }

        var imports = ReadExports(compilation);
        var abi = calls.Select(c => c.Export).Concat(imports).OrderBy(c => c.Number).ToArray();
        var duplicateNumbers = new HashSet<ulong>(abi.GroupBy(c => c.Number).Where(g => g.Count() > 1).Select(g => g.Key));
        var duplicateNames = new HashSet<string>(abi.GroupBy(c => c.Name, StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key), StringComparer.Ordinal);
        foreach (var call in calls)
        {
            if (duplicateNumbers.Contains(call.Export.Number))
            {
                Report(output, DiagnosticDescriptors.DuplicateNumber, call.Location, Number(call.Export.Number));
            }

            if (duplicateNames.Contains(call.Export.Name))
            {
                Report(output, DiagnosticDescriptors.InvalidName, call.Location, call.Export.Name);
            }
        }

        // Imported-only collisions still make the consuming kernel's ABI ambiguous.
        DuplicateImports(output, calls, duplicateNumbers, duplicateNames);
        if (duplicateNumbers.Count != 0 || duplicateNames.Count != 0)
        {
            return;
        }

        if (calls.Count != 0)
        {
            var source = ManagedEmitter.Emit(calls.OrderBy(c => c.Export.Number), isCommon, ExportKey);
            output.AddSource("Syscalls.g.cs", SourceText.From(source, Encoding.UTF8));
        }

        output.AddSource("SyscallHeader.g.cs", SourceText.From(CHeader.Emit(abi, firstExtension), Encoding.UTF8));
    }

    private static void DuplicateImports(SourceProductionContext output, List<Call> calls,
        HashSet<ulong> numbers, HashSet<string> names)
    {
        foreach (ulong number in numbers.OrderBy(n => n))
        {
            if (!calls.Any(c => c.Export.Number == number))
            {
                Report(output, DiagnosticDescriptors.DuplicateNumber, Location.None, Number(number));
            }
        }

        foreach (string name in names.OrderBy(n => n, StringComparer.Ordinal))
        {
            if (!calls.Any(c => c.Export.Name == name))
            {
                Report(output, DiagnosticDescriptors.InvalidName, Location.None, name);
            }
        }
    }

    private static bool IsSupportedMethod(IMethodSymbol method) =>
        method is { MethodKind: MethodKind.Ordinary, IsStatic: true, IsGenericMethod: false, IsExtensionMethod: false,
            ReturnsByRef: false, ReturnsByRefReadonly: false, IsVararg: false,
            ContainingType: { TypeKind: TypeKind.Class, ContainingType: null, IsGenericType: false,
                IsFileLocal: false, IsRecord: false } } &&
        (method.PartialDefinitionPart is not null || method.PartialImplementationPart is not null) &&
        method.Parameters.All(p => p.RefKind == RefKind.None && !p.IsParams);

    private static string? CTypeFor(ITypeSymbol type)
    {
        var scalar = (type as INamedTypeSymbol)?.EnumUnderlyingType ?? type;
        return scalar.SpecialType switch
        {
            SpecialType.System_SByte => "int8_t",
            SpecialType.System_Byte => "uint8_t",
            SpecialType.System_Int16 => "int16_t",
            SpecialType.System_UInt16 => "uint16_t",
            SpecialType.System_Int32 => "int32_t",
            SpecialType.System_UInt32 => "uint32_t",
            SpecialType.System_Int64 => "int64_t",
            SpecialType.System_UInt64 => "uint64_t",
            SpecialType.System_IntPtr => "intptr_t",
            SpecialType.System_UIntPtr => "uintptr_t",
            _ => null,
        };
    }

    private static IEnumerable<Export> ReadExports(Compilation compilation)
    {
        var metadataType = compilation.GetTypeByMetadataName("System.Reflection.AssemblyMetadataAttribute");
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            foreach (var attribute in assembly.GetAttributes())
            {
                var arguments = attribute.ConstructorArguments;
                if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, metadataType) ||
                    arguments.Length != 2 || arguments[0].Value is not ExportKey || arguments[1].Value is not string encoded)
                {
                    continue;
                }

                string[] fields = encoded.Split('|');
                if (fields.Length != 3 || !ulong.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture,
                    out ulong number) || !IsCName(fields[1]))
                {
                    continue;
                }

                string[] types = fields[2].Length == 0 ? [] : fields[2].Split(',');
                if (types.Length <= 6 && types.All(CHeader.IsArgumentType))
                {
                    yield return new(number, fields[1], types);
                }
            }
        }
    }

    private static bool IsCName(string name) => name.Length > 0 && name[0] is >= 'a' and <= 'z' &&
        name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');

    private static string ToSnakeCase(string name)
    {
        var result = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            char current = name[i];
            if (char.IsUpper(current) && i > 0 && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]) ||
                (i + 1 < name.Length && char.IsUpper(name[i - 1]) && char.IsLower(name[i + 1]))))
            {
                result.Append('_');
            }

            result.Append(char.ToLowerInvariant(current));
        }

        return result.ToString();
    }

    internal static string Number(ulong number) => number.ToString(CultureInfo.InvariantCulture);

    private static void Report(SourceProductionContext output, DiagnosticDescriptor descriptor, Location? location,
        params object[] arguments) => output.ReportDiagnostic(Diagnostic.Create(descriptor, location, arguments));

    internal enum ParameterKind { Context, Scalar, Pointer, Memory }
    internal sealed record Parameter(ParameterKind Kind, string ManagedType, string CType, int Register);
    internal sealed record Export(ulong Number, string Name, string[] CTypes);
    internal sealed record Call(Export Export, IMethodSymbol Method, Location? Location,
        List<Parameter> Parameters, bool WideUnsignedResult);
}
