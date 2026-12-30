using Goodb.Abstractions.Querying;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 063 beside 049: <c>on conflict</c> on the partial unique index that the table of an external entity has. The schema
/// is here and not among those of the repository, which are all applied to empty databases; the statements are those
/// that the generator writes for it.
/// </summary>
public sealed class IndexExternalConflictConformanceTests
{
    private const string Schema = """
        module index_external

        external entity Coupon {
          id: Int @primary
          code: String
          label: String
          deleted_at: Int?

          rules {
            unique(code, where: deleted_at is null)
          }
        }

        mutation take(id: Int, code: String, label: String) {
          insert Coupon c matched by c.code { c.id = id; c.code = code; c.label = label }
          else discard
        }

        mutation take_any(id: Int, code: String, label: String) {
          insert Coupon c { c.id = id; c.code = code; c.label = label }
          else discard
        }

        mutation renew(id: Int, code: String, label: String) {
          insert Coupon c matched by c.code { c.id = id; c.code = code; c.label = label }
          else update { c.label = label }
        }
        """;

    [Test]
    [Arguments("postgres", "index_external.coupon")]
    [Arguments("sqlite", "\"index_external.coupon\"")]
    public async Task A_conflict_finds_the_partial_unique_index_that_an_external_table_has(
        string provider,
        string table
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        // Goodb made neither a schema nor a table of it.
        if (provider == "postgres")
        {
            await harness.ExecuteAsync("CREATE SCHEMA index_external");
        }

        await harness.ExecuteAsync(
            $"CREATE TABLE {table} (id integer PRIMARY KEY, code text NOT NULL, label text NOT NULL, deleted_at integer)"
        );

        await harness.ExecuteAsync(
            $"CREATE UNIQUE INDEX coupon_live ON {table} (code) WHERE deleted_at IS NULL"
        );

        var quoted =
            provider == "postgres" ? "\"index_external\".\"coupon\"" : "\"index_external.coupon\"";

        var statements = Statements().Where(x => x.Contains(quoted)).ToList();

        var targeted = statements.Single(x =>
            x.Contains("(\"code\") WHERE") && x.Contains("NOTHING")
        );

        var untargeted = statements.Single(x => x.Contains("ON CONFLICT DO NOTHING"));
        var updating = statements.Single(x => x.Contains("DO UPDATE"));

        await using var session = await harness.Factory.OpenSessionAsync();

        async Task Run(string sql, int id, string label) =>
            await session.ExecuteWriteAsync(
                new PreparedStatement(
                    sql,
                    parameters =>
                    {
                        parameters.Write(1, id);
                        parameters.Write(2, "a");
                        parameters.Write(3, label);

                        if (sql == updating)
                        {
                            parameters.Write(4, label);
                        }
                    }
                )
            );

        var all = $"SELECT id || ' ' || code || ' ' || label FROM {table}";

        await Run(targeted, 1, "v1");
        await Run(targeted, 2, "v2");
        await Run(untargeted, 3, "v3");

        // The second and the third conflict, and write nothing.
        await Assert.That(string.Join(", ", await harness.RowsAsync(all))).IsEqualTo("1 a v1");

        await Run(updating, 4, "v4");

        await Assert.That(string.Join(", ", await harness.RowsAsync(all))).IsEqualTo("1 a v4");
    }

    // The texts of both databases, as the bindings of the project would run them.
    private static IReadOnlyList<string> Statements()
    {
        var compilation = CSharpCompilation.Create("IndexExternal");

        var run = CSharpGeneratorDriver
            .Create(new Goodb.SourceGeneration.GoodbGenerator())
            .AddAdditionalTexts([new InlineSchema()])
            .RunGenerators(compilation)
            .GetRunResult();

        return
        [
            .. run
                .GeneratedTrees.SelectMany(x => x.GetRoot().DescendantTokens())
                .Where(x => x.Parent is LiteralExpressionSyntax)
                .Select(x => x.ValueText)
                .Where(x => x.Contains("ON CONFLICT"))
                .Distinct(),
        ];
    }

    private sealed class InlineSchema : AdditionalText
    {
        public override string Path => "schema/index_external.goql";

        public override SourceText GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(Schema);
    }
}
