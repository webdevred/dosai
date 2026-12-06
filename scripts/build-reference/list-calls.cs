#:package Microsoft.CodeAnalysis.CSharp@5.9.0
#:property PublishAot=false
#:property NoWarn=CS8524

using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

public static class Program
{
    /// <summary>
    ///     Lists the calls a project's own compilation binds when it is compiled the way its build compiles it.
    ///     Arguments: the project directory, then the JSON of <c>dotnet msbuild -getItem</c> for its
    ///     ReferencePathWithRefAssemblies, Compile and Analyzer items and its DefineConstants, LangVersion,
    ///     Nullable and OutputType properties.
    /// </summary>
    public static int Main(string[] args)
    {
        var projectDirectory = Path.GetFullPath(args[0]);
        using var document = JsonDocument.Parse(File.ReadAllText(args[1]));
        var properties = document.RootElement.GetProperty("Properties");
        var items = document.RootElement.GetProperty("Items");

        var parseOptions = ParseOptions(properties);
        var trees = items.GetProperty("Compile")
            .EnumerateArray()
            .Select(item => Path.GetFullPath(Path.Combine(projectDirectory, item.GetProperty("Identity").GetString()!)))
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), parseOptions, path))
            .ToList();
        if (trees.Count == 0)
        {
            Console.Error.WriteLine("reference: MSBuild gave no Compile items; a project with several target frameworks needs -p:TargetFramework=<one of them>");
            return 2;
        }

        var referenceItems = items.GetProperty("ReferencePathWithRefAssemblies").EnumerateArray().ToList();
        var references = referenceItems.Select(Reference).ToList();
        var origins = referenceItems
            .GroupBy(item => Path.GetFullPath(item.GetProperty("Identity").GetString()!), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => Origin(group.First()), StringComparer.Ordinal);
        var options = new CSharpCompilationOptions(
            Text(properties, "OutputType").Equals("Exe", StringComparison.OrdinalIgnoreCase) ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary
            , nullableContextOptions: Nullable(Text(properties, "Nullable"))
            , allowUnsafe: true
        );
        var compilation = CSharpCompilation.Create("Reference", trees, references, options);
        if (items.TryGetProperty("Analyzer", out var analyzers))
        {
            compilation = WithGeneratedSources(compilation, analyzers, parseOptions);
        }

        var errorList = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
        foreach (var error in errorList.Take(5))
        {
            Console.Error.WriteLine($"reference error: {error}");
        }

        var ownTrees = trees.Where(tree => !IsBuildOutput(Path.GetRelativePath(projectDirectory, tree.FilePath))).ToList();
        var roots = 0;
        var skippedNameOf = 0;
        var removedByCompiler = 0;
        foreach (var tree in ownTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            var file = Path.GetRelativePath(projectDirectory, tree.FilePath);
            foreach (var root in OperationRoots(model, tree))
            {
                roots++;
                foreach (var call in Calls(root))
                {
                    if (call.Kind == CallKind.InsideNameOf)
                    {
                        skippedNameOf++;
                        continue;
                    }

                    if (call.Kind == CallKind.RemovedByCompiler)
                    {
                        removedByCompiler++;
                        continue;
                    }

                    var start = call.Operation.Syntax.GetLocation().GetLineSpan().StartLinePosition;
                    var assembly = call.Method.ContainingAssembly;
                    var origin = compilation.GetMetadataReference(assembly) is PortableExecutableReference { FilePath: { } path }
                        ? origins.GetValueOrDefault(Path.GetFullPath(path), "unknown")
                        : "source";
                    Console.WriteLine(
                        $"{file}\t{start.Line + 1}\t{start.Character + 1}\t{Label(call.Kind)}\t{Signature(call.Method)}\t{assembly.Identity.Name}\t{origin}"
                    );
                }
            }
        }

        Console.Error.WriteLine(
            $"reference: {trees.Count} compile items, {references.Count} references, "
            + $"{compilation.SyntaxTrees.Count()} trees with generated ones, {errorList.Count} errors, "
            + $"{roots} operation roots, {skippedNameOf} accessor calls inside nameof left out, "
            + $"{removedByCompiler} calls the compiler removes left out"
        );
        return 0;
    }

    private enum CallKind
    {
        Ordinary,
        InsideExpressionTree,
        InsideNameOf,
        RemovedByCompiler
    }

    private sealed record Call(IOperation Operation, IMethodSymbol Method, CallKind Kind);

    private static string Label(CallKind kind)
    {
        return kind switch
        {
            CallKind.Ordinary => "call",
            CallKind.InsideExpressionTree => "expression-tree",
            CallKind.InsideNameOf => "nameof",
            CallKind.RemovedByCompiler => "removed"
        };
    }

    private static bool IsBuildOutput(string relativePath)
    {
        var first = relativePath.Split('/', '\\')[0];
        return first is "obj" or "bin";
    }

    private static string Text(JsonElement properties, string name)
    {
        return properties.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
    }

    private static CSharpParseOptions ParseOptions(JsonElement properties)
    {
        var defines = Text(properties, "DefineConstants")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var version = LanguageVersionFacts.TryParse(Text(properties, "LangVersion"), out var parsed)
            ? parsed
            : LanguageVersion.Latest;
        return new CSharpParseOptions(version, preprocessorSymbols: defines);
    }

    private static NullableContextOptions Nullable(string value)
    {
        return value switch
        {
            "enable" => NullableContextOptions.Enable,
            "warnings" => NullableContextOptions.Warnings,
            "annotations" => NullableContextOptions.Annotations,
            _ => NullableContextOptions.Disable
        };
    }

    private static string ItemMetadata(JsonElement item, string name)
    {
        return item.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
    }

    private static string Origin(JsonElement item)
    {
        var packageId = ItemMetadata(item, "NuGetPackageId");
        return (ItemMetadata(item, "ReferenceSourceTarget"), ItemMetadata(item, "FrameworkReferenceName"), packageId) switch
        {
            ("ProjectReference", _, _) => $"project:{Path.GetFileNameWithoutExtension(ItemMetadata(item, "MSBuildSourceProjectFile"))}",
            (_, { Length: > 0 } framework, _) => $"framework:{framework}@{ItemMetadata(item, "FrameworkReferenceVersion")}",
            (_, _, "NETStandard.Library") => "framework:NETStandard.Library",
            (_, _, var id) when id.StartsWith("Microsoft.NETFramework.ReferenceAssemblies", StringComparison.OrdinalIgnoreCase) => "framework:.NETFramework",
            (_, _, { Length: > 0 }) => $"nuget:{packageId}@{ItemMetadata(item, "NuGetPackageVersion")}",
            _ => "file"
        };
    }

    private static MetadataReference Reference(JsonElement item)
    {
        var reference = MetadataReference.CreateFromFile(item.GetProperty("Identity").GetString()!);
        var aliases = item.TryGetProperty("Aliases", out var value) ? value.GetString() : null;
        return string.IsNullOrWhiteSpace(aliases)
            ? reference
            : reference.WithAliases(aliases.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private static CSharpCompilation WithGeneratedSources(
        CSharpCompilation compilation
        , JsonElement analyzers
        , CSharpParseOptions parseOptions
    )
    {
        var loader = new Loader();
        var generators = analyzers.EnumerateArray()
            .Select(item => new AnalyzerFileReference(item.GetProperty("Identity").GetString()!, loader))
            .SelectMany(reference => reference.GetGeneratorsForAllLanguages())
            .ToList();
        CSharpGeneratorDriver
            .Create(generators, parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
        return (CSharpCompilation)updated;
    }

    private static IEnumerable<IOperation> OperationRoots(SemanticModel model, SyntaxTree tree)
    {
        return tree.GetRoot()
            .DescendantNodesAndSelf()
            .Select(node => model.GetOperation(node))
            .OfType<IOperation>()
            .Where(operation => operation.Parent is null && operation.Kind != OperationKind.Attribute);
    }

    private static IEnumerable<Call> Calls(IOperation root)
    {
        var pending = new Stack<(IOperation Operation, CallKind Kind)>();
        pending.Push((root, CallKind.Ordinary));
        while (pending.Count > 0)
        {
            var (operation, inherited) = pending.Pop();
            var kind = operation switch
            {
                INameOfOperation => CallKind.InsideNameOf,
                IInvocationOperation invocation when inherited == CallKind.Ordinary && IsRemovedByCompiler(invocation) => CallKind.RemovedByCompiler,
                IAnonymousFunctionOperation lambda when inherited == CallKind.Ordinary && IsExpressionTree(lambda) => CallKind.InsideExpressionTree,
                _ => inherited
            };
            foreach (var method in Targets(operation))
            {
                yield return new Call(operation, method, kind);
            }

            foreach (var child in operation.ChildOperations.Reverse())
            {
                pending.Push((child, kind));
            }
        }
    }

    private static bool IsRemovedByCompiler(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod.OriginalDefinition;
        if (method.IsPartialDefinition && method.PartialImplementationPart is null)
        {
            return true;
        }

        var conditions = ConditionalSymbols(method).ToList();
        var defined = invocation.Syntax.SyntaxTree.Options.PreprocessorSymbolNames.ToHashSet(StringComparer.Ordinal);
        return conditions.Count > 0 && !conditions.Any(defined.Contains);
    }

    private static IEnumerable<string> ConditionalSymbols(IMethodSymbol method)
    {
        for (var current = method; current is not null; current = current.OverriddenMethod)
        {
            foreach (var attribute in current.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() == "System.Diagnostics.ConditionalAttribute"
                    && attribute.ConstructorArguments is [{ Value: string symbol }])
                {
                    yield return symbol;
                }
            }
        }
    }

    private static bool IsExpressionTree(IAnonymousFunctionOperation lambda)
    {
        var converted = lambda.SemanticModel?.GetTypeInfo(lambda.Syntax).ConvertedType;
        return converted?.OriginalDefinition.ToDisplayString() == "System.Linq.Expressions.Expression<TDelegate>";
    }

    private static IEnumerable<IMethodSymbol> Targets(IOperation operation)
    {
        return operation switch
        {
            IInvocationOperation invocation => [invocation.TargetMethod],
            IObjectCreationOperation { Constructor: { } constructor } => [constructor],
            IPropertyReferenceOperation property => Accessors(property),
            _ => []
        };
    }

    private static IEnumerable<IMethodSymbol> Accessors(IPropertyReferenceOperation operation)
    {
        var current = (IOperation)operation;
        var parent = operation.Parent;
        while (parent is IConversionOperation or IParenthesizedOperation)
        {
            current = parent;
            parent = parent.Parent;
        }

        var getter = operation.Property.GetMethod;
        var setter = operation.Property.SetMethod;
        IMethodSymbol?[] accessors = parent switch
        {
            ISimpleAssignmentOperation assignment when ReferenceEquals(assignment.Target, current) => [setter],
            ICompoundAssignmentOperation compound when ReferenceEquals(compound.Target, current) => [getter, setter],
            ICoalesceAssignmentOperation coalesce when ReferenceEquals(coalesce.Target, current) => [getter, setter],
            IIncrementOrDecrementOperation => [getter, setter],
            _ => [getter]
        };
        return accessors.OfType<IMethodSymbol>();
    }

    private static string Signature(IMethodSymbol method)
    {
        var definition = (method.ReducedFrom ?? method).OriginalDefinition;
        var name = definition.MethodKind switch
        {
            MethodKind.Constructor => ".ctor",
            MethodKind.LocalFunction => $"<{definition.ContainingSymbol.Name}>{definition.Name}",
            _ => definition.MetadataName.Split('`')[0]
        };
        var parameters = string.Join(",", definition.Parameters.Select(parameter => Display(parameter.Type)));
        return $"{Display(definition.ContainingType)}.{name}({parameters})";
    }

    private static string Display(ITypeSymbol type)
    {
        return type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", "", StringComparison.Ordinal);
    }

    private sealed class Loader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath)
        {
        }

        public Assembly LoadFromPath(string fullPath)
        {
            return Assembly.LoadFrom(fullPath);
        }
    }
}
