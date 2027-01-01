using System.IO;
using System.Linq;
using System.Text.Json;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Language.Tests.LineEnds;

/// <summary>
/// Where an item ends, by the list that <c>tooling/grammar/validate-grammar.sh</c> holds both Tree-sitter grammars to.
/// </summary>
public sealed class LineEndCasesTests
{
    [Test]
    [MethodDataSource(nameof(Taken))]
    public async Task Reads_each_text_as_what_it_means(LineEndCase listed)
    {
        var written = Read(listed.Language, listed.Text);
        var meant = Read(listed.Language, listed.Means!);

        await Assert.That(written.Codes).IsEmpty();
        await Assert.That(meant.Codes).IsEmpty();
        await Assert.That(written.Model).IsEqualTo(meant.Model);
    }

    [Test]
    [MethodDataSource(nameof(Refused))]
    public async Task Refuses_each_text_with_the_listed_code(LineEndCase listed)
    {
        var read = Read(listed.Language, listed.Text);

        await Assert.That(read.Codes).IsEquivalentTo([listed.Refused!]);
    }

    [Test]
    public async Task Each_case_says_one_thing_and_has_a_name_of_its_own()
    {
        var cases = Cases();

        await Assert.That(cases.Where(x => x.Means is null == x.Refused is null)).IsEmpty();
        await Assert.That(cases.Where(x => x.Language is not ("goql" or "goml"))).IsEmpty();
        await Assert.That(cases.Where(x => x.Grammars is not (null or "take"))).IsEmpty();
        await Assert.That(cases.GroupBy(x => x.Name).Where(x => x.Count() > 1)).IsEmpty();
    }

    // The names of a file are read before its declarations, by the same words: 'entity' is no name of the scalar.
    [Test]
    public async Task A_scalar_without_a_name_takes_no_declaration_below_it()
    {
        var read = ReadSchema("module app\nalias X = A\nscalar\nentity A { id: Int @primary }");
        var names = FileDeclarations.Read(
            "app.goql",
            "module app\nscalar\nentity A { id: Int @primary }"
        );

        await Assert.That(read.Codes).IsEquivalentTo(["ORM001"]);
        await Assert.That(names.Named.Select(x => x.Name)).IsEquivalentTo(["A"]);
    }

    public static IEnumerable<LineEndCase> Taken() => Cases().Where(x => x.Means is not null);

    public static IEnumerable<LineEndCase> Refused() => Cases().Where(x => x.Refused is not null);

    private static (IReadOnlyList<string> Codes, string Model) Read(string language, string text) =>
        language == "goml" ? ReadMigration(text) : ReadSchema(text);

    private static (IReadOnlyList<string> Codes, string Model) ReadMigration(string text)
    {
        var file = MigrationParser.Parse("migrations/0001_test.goml", text);

        return (CodesOf(file.Diagnostics), ModelOf(file.Statements));
    }

    // Both parsers read the same file: one its declarations, the other its units.
    private static (IReadOnlyList<string> Codes, string Model) ReadSchema(string text)
    {
        const string path = "app.goql";
        var names = ProjectNames.Resolve([FileDeclarations.Read(path, text)]).Files[0];

        var schema = SchemaParser.Parse(
            path,
            text,
            names.Module,
            SchemaValidator.Takes,
            SchemaValidator.TakesOverEntity
        );

        var units = UnitParser.Parse(path, text, names.Module);

        return (
            CodesOf(schema.Diagnostics.Concat(units.Diagnostics)),
            ModelOf(schema) + ModelOf(units)
        );
    }

    // A view and a condition keep their text as it was written, which differs where the items end in another way.
    private static string ModelOf(object model) =>
        string.Concat(ModelText.Of(model).Where(x => x != ';' && !char.IsWhiteSpace(x)));

    private static IReadOnlyList<string> CodesOf(IEnumerable<DiagnosticInfo> diagnostics) =>
        [.. diagnostics.Select(x => x.Descriptor.Id).Distinct()];

    private static LineEndCase[] Cases() =>
        JsonSerializer.Deserialize<LineEndCase[]>(
            File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "LineEnds", "line-end-cases.json")
            ),
            JsonSerializerOptions.Web
        )!;
}

/// <summary>A text, and what its line ends and separators mean.</summary>
/// <param name="Name">What the case shows.</param>
/// <param name="Language">The ending of its files: <c>goql</c> or <c>goml</c>.</param>
/// <param name="Text">The text.</param>
/// <param name="Means">Another text that says the same, with its items ended in another way, or null where it is refused.</param>
/// <param name="Refused">The code of the error, or null where it is taken.</param>
/// <param name="Grammars"><c>take</c> where the grammars read on purpose what the compiler refuses.</param>
public sealed record LineEndCase(
    string Name,
    string Language,
    string Text,
    string? Means = null,
    string? Refused = null,
    string? Grammars = null
)
{
    public override string ToString() => Name;
}
