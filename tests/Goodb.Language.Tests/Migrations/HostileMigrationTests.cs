using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Language.Tests.Migrations.ParsedMigrations;

namespace Goodb.Language.Tests.Migrations;

// A file made to hurt is an error with a place, and costs no more than its length. A reading that were quadratic in
// these sizes would take minutes.
[NotInParallel]
public sealed class HostileMigrationTests
{
    private static readonly System.TimeSpan Budget = System.TimeSpan.FromSeconds(20);

    [Test]
    [Arguments("", "@a(", "")]
    [Arguments("alter entity A { add ", "@a(", "")]
    [Arguments("create entity A { ", "@check(", "")]
    [Arguments("", "@a(", ")")]
    [Arguments("alter entity A { add x: Int = ", "(", "")]
    [Arguments("alter entity A { add @check(", "(", "")]
    [Arguments("alter entity A { add @check(a", " && a", "")]
    [Arguments("alter entity A { add @check(a", ".a", "")]
    [Arguments("", "{", "")]
    [Arguments("", "}", "")]
    [Arguments("", "declare { ", "")]
    [Arguments("", "create entity A { ", "")]
    [Arguments("", "x ", "")]
    [Arguments("", "drop ", "")]
    [Arguments("", "sql( ", "")]
    [Arguments("", ") { ", "")]
    [Arguments("", "sql { ", "")]
    [Arguments("", "sql { SELECT $$ } ", "")]
    [Arguments("", "sql { SELECT [ } ", "]}")]
    [Arguments("", "sql { $a", "")]
    [Arguments("sql { ", "$a(", "")]
    [Arguments("sql(sqlite) { ", ":a(", "")]
    [Arguments("", "sql { $a$ } ; ", "")]
    [Arguments("sql(postgres) { $ab$ ", "$a ", "}")]
    [Arguments("", "sql { COMMIT; } ", "")]
    public async Task Is_refused_in_time(string start, string repeated, string end)
    {
        var text = new StringBuilder(start);

        while (text.Length < 400_000)
        {
            text.Append(repeated);
        }

        // The end once, save that of the parentheses, which closes some of the many that are open.
        for (var i = 0; i < (end == ")" ? 1000 : 1); i++)
        {
            text.Append(end);
        }

        var watch = Stopwatch.StartNew();
        var file = Parse(text.ToString());

        await Assert.That(watch.Elapsed).IsLessThan(Budget);
        await Assert.That(file.Diagnostics.Count).IsGreaterThan(0);
        await Assert.That(file.Diagnostics.All(x => x.Location is not null)).IsTrue();
    }

    // The same reading of parentheses is that of a schema.
    [Test]
    public async Task Is_refused_in_time_as_a_schema()
    {
        var text = string.Concat(Enumerable.Repeat("@a(", 130_000));
        var watch = Stopwatch.StartNew();

        SchemaParser.Parse(
            "schema.goql",
            text,
            ModuleNames.None,
            SchemaValidator.Takes,
            SchemaValidator.TakesOverEntity
        );

        await Assert.That(watch.Elapsed).IsLessThan(Budget);
    }

    // The parser of units reads annotations from a new place each time: what one of them costs is its declaration.
    [Test]
    public async Task Is_refused_in_time_as_units()
    {
        var text = string.Concat(Enumerable.Repeat("@a(1 2) scalar S extending Int;\n", 50_000));
        var watch = Stopwatch.StartNew();

        UnitParser.Parse("units.goql", text, ModuleNames.None);

        await Assert.That(watch.Elapsed).IsLessThan(Budget);
    }

    [Test]
    public async Task Limits_the_depth_of_a_check_as_a_schema_does()
    {
        var file = Parse($"alter entity A {{ add @check({new string('(', 100_000)}a); }}");

        await Assert.That(Messages(file)).Contains("an expression nests at most 128 deep");
    }

    // Random pieces of the language: the parser always ends, and every error has its place.
    [Test]
    public async Task Never_fails_on_any_text()
    {
        string[] pieces =
        [
            "create",
            "alter",
            "entity",
            "module",
            "rename",
            "to",
            "keep",
            "restore",
            "drop",
            "declare",
            "run",
            "sql",
            "todo",
            "without",
            "transaction",
            "add",
            "remove",
            "constraint",
            "insert",
            "update",
            "delete",
            "A",
            "x",
            "Int",
            "Set",
            "<",
            ">",
            ":",
            "?",
            "=",
            ";",
            ",",
            ".",
            "(",
            ")",
            "{",
            "}",
            "@unique",
            "@check",
            "@table",
            "@schema",
            "@",
            "\"s\"",
            "1",
            "-",
            "std",
            "::",
            "now",
            "postgres",
            "'",
            "$$",
            "/*",
            "name",
        ];

        var random = new System.Random(230);
        var unplaced = 0;

        for (var run = 0; run < 30_000; run++)
        {
            var text = string.Join(
                " ",
                Enumerable.Range(0, random.Next(30)).Select(_ => pieces[random.Next(pieces.Length)])
            );

            unplaced += Parse(text).Diagnostics.Count(x => x.Location is null);
        }

        await Assert.That(unplaced).IsEqualTo(0);
    }
}
