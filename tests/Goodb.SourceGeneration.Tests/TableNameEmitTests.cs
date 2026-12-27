using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 027: what each database calls a table, and what the snapshot says of the name.</summary>
public sealed class TableNameEmitTests
{
    private const string Schema = """
        module app;

        @table("targets")
        entity Target { id: Int @primary; name: String; owners: Set<Owner>; }
        entity Owner { id: Int @primary; target: Target; }

        query shaped() { from t in Target select t { id, owners: { id } } }
        query navigated() { from o in Owner select { name = o.target.name } }
        mutation add(id: Int) { insert Target t { t.id = id, t.name = "a" } }
        """;

    [Test]
    public async Task A_name_from_db_is_the_table_on_SQLite_and_stays_in_its_schema_on_PostgreSQL()
    {
        var generated = Generate(Schema);

        await Assert.That(generated).Contains("FROM \"targets\" \"t\"");
        await Assert.That(generated).Contains("INSERT INTO \"targets\"");
        await Assert.That(generated).Contains("REFERENCES \"targets\" (\"id\")");
        await Assert.That(generated).Contains("JOIN \"targets\" \"target\"");
        await Assert.That(generated).Contains("INSERT INTO \"app\".\"targets\"");
        await Assert.That(generated).DoesNotContain("\"app.targets\"");
    }

    [Test]
    public async Task The_snapshot_marks_a_name_from_db_on_the_table_and_on_what_refers_to_it()
    {
        var generated = Generate(Schema);
        var snapshot = generated[
            generated.IndexOf("class __GoodbSchemaSnapshot", StringComparison.Ordinal)..
        ];

        await Assert.That(snapshot.Split("IsNameExplicit = true").Length - 1).IsEqualTo(2);
        await Assert.That(snapshot).Contains("\"app\", \"targets\",");
    }

    private static string Generate(string source)
    {
        var result = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("app.goql", source))
            .RunGenerators(CSharpCompilation.Create("tables"))
            .GetRunResult();

        var text = new StringBuilder();

        foreach (
            var file in result
                .Results[0]
                .GeneratedSources.OrderBy(x => x.HintName, StringComparer.Ordinal)
        )
        {
            text.Append(file.SourceText);
        }

        return text.ToString().Replace("\\\"", "\"");
    }
}
