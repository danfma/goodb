using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Runs the generator over one schema plus the units under test.</summary>
internal static class UnitRun
{
    private const string Schema = """
        module app

        entity Author { id: Uuid @primary; name: String; nick: String? }

        entity Article {
          id: Uuid @primary
          title: String
          words: Int
          rating: Double?
          price: Decimal
          done: Bool
          created: DateTime
          order: Int
          writer: Author
          editor: Author?
          tags: Set<Tag>
        }

        entity Tag { id: Uuid @primary; label: String; article: Article }
        """;

    public static GeneratorDriverRunResult Of(string units) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n\n{units}"))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

    public static string Generated(string units) =>
        string.Join("\n", Of(units).GeneratedTrees.Select(x => x.ToString()));

    /// <summary>What C# says of the generated code.</summary>
    public static IReadOnlyList<Diagnostic> CompileErrors(string units) =>
        GeneratedCodeCompilation.Errors($"{Schema}\n\n{units}", string.Empty);

    public static string[] DiagnosticIds(string units) =>
        [.. Of(units).Diagnostics.Select(x => x.Id)];

    /// <summary>Each diagnostic as <c>ID 'source text it points at': message</c>.</summary>
    public static string[] Diagnostics(string declarations)
    {
        var source = $"{Schema}\n\n{declarations}";

        return
        [
            .. Of(declarations)
                .Diagnostics.Select(x =>
                {
                    var span = x.Location.SourceSpan;
                    var text = source.Substring(span.Start, span.Length);
                    var message = x.GetMessage(CultureInfo.InvariantCulture);

                    return $"{x.Id} '{text}': {message}";
                }),
        ];
    }

    /// <summary>The diagnostics of one more entity in the schema, written like <see cref="Diagnostics"/>.</summary>
    public static string[] SchemaDiagnostics(string entity) => Diagnostics(entity);
}
