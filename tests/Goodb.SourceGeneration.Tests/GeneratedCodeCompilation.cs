using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Compiles what the generator emits, together with user code, and returns the C# errors.</summary>
internal static class GeneratedCodeCompilation
{
    public static IReadOnlyList<Diagnostic> Errors(string goql, string userCode)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);

        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(x => MetadataReference.CreateFromFile(x));

        var compilation = CSharpCompilation.Create(
            "Generated",
            [CSharpSyntaxTree.ParseText(userCode, parseOptions)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        CSharpGeneratorDriver
            .Create(
                generators: [new GoodbGenerator().AsSourceGenerator()],
                additionalTexts: [new TestAdditionalText("schema/app.goql", goql)],
                parseOptions: parseOptions
            )
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        return [.. output.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error)];
    }
}
