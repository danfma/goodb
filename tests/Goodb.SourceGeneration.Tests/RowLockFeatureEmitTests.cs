using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A row lock (059) in a unit that also has what another feature writes.</summary>
public sealed class RowLockFeatureEmitTests
{
    // 041: a policed table and a row lock are two things the session holds the statement to.
    [Test]
    public async Task A_policed_table_that_is_locked_asks_for_the_values_and_for_a_transaction()
    {
        const string source = """
            module app;

            session tenant: Uuid;

            @postgres::policy(tenant == session::tenant)
            entity Job { id: Int @primary; tenant: Uuid; }

            query take_jobs() {
              from j in Job where j.tenant == session::tenant order by j.id for update skip locked select j
            }
            """;

        var generated = Generated(source);

        await Assert.That(generated).Contains("PolicedTables = [");
        await Assert
            .That(generated)
            .Contains(", LocksRows = true, UnitReadsSessionValues = true }");
        await Assert.That(generated).Contains("FOR UPDATE OF \"j\" SKIP LOCKED\n");
        await Assert.That(Errors(source)).IsEmpty();
    }

    // 044: the value is cast to the type of the column, and the lock stays at the end.
    [Test]
    public async Task A_column_of_another_type_is_compared_in_a_locked_query()
    {
        const string source = """
            module app;

            scalar Email extending String @postgres::column_type("citext");

            entity Account { id: Uuid @primary @postgres::column_type("varchar(36)"); email: Email; }

            query locked(mail: String, id: Uuid) {
              from a in Account where a.email == mail && a.id == id for update select a
            }
            """;

        var generated = Generated(source);

        await Assert.That(generated).Contains("::citext");
        await Assert.That(generated).Contains("::varchar");
        await Assert.That(generated).Contains("FOR UPDATE OF \"a\"\n");
        await Assert.That(Errors(source)).IsEmpty();
    }

    // 047: the join of the item and the read of the values stay out of the lock, which is in the block of the page.
    [Test]
    public async Task The_item_of_a_map_and_the_values_of_an_entity_are_not_locked()
    {
        const string source = """
            module app;

            entity Maker { id: Int @primary; emails: Set<String>(from: Contact, value: address); }
            entity Contact { id: Int @primary; maker: Maker; address: String; }
            entity Ware {
              id: Int @primary;
              maker: Maker?;
              labels: Map<String, String>;
              titles: Map<String, Title>(key: locale);
              texts: Set<String>(from: Title, value: text);
            }
            @unique(ware, locale)
            entity Title { id: Int @primary; ware: Ware; locale: String; text: String; }

            query page(locale: String, count: Int) {
              from w in Ware
              order by w.titles[locale]?.text, w.id
              take count
              for update skip locked
              select w { id, label = w.labels[locale], heading = w.titles[locale] { text }, texts, maker: { id, emails } }
            }
            """;

        var generated = Generated(source);

        await Assert.That(generated).Contains("FOR UPDATE OF \"w\" SKIP LOCKED) \"w\"");
        await Assert.That(generated.Split("FOR UPDATE").Length - 1).IsEqualTo(1);
        await Assert.That(Errors(source)).IsEmpty();
    }

    // 045: the parameter is converted on its way in, the row on its way out, and SQLite is still refused.
    [Test]
    public async Task A_locked_query_converts_the_types_of_the_user()
    {
        const string source = """
            module app;

            scalar Key extending Int @csharp("App.Key", converter: "App.KeyConverter");

            entity Job { id: Key @primary; }

            query locked(id: Key) {
              from j in Job where j.id == id for no key update nowait select j
            }
            """;

        const string userCode = """
            namespace App
            {
                public readonly record struct Key(int Value);

                public sealed class KeyConverter : Goodb.Abstractions.Mapping.IDatabaseConverter<Key, int>
                {
                    public static Key FromDatabase(int value) => new(value);

                    public static int ToDatabase(Key value) => value.Value;
                }
            }
            """;

        var generated = Generated(source);

        await Assert.That(generated).Contains("KeyConverter.ToDatabase(");
        await Assert.That(generated).Contains("KeyConverter.FromDatabase(");
        await Assert.That(generated).Contains("{ LocksRows = true };");
        await Assert.That(generated).Contains("throw new global::System.NotSupportedException(");
        await Assert.That(Errors(source, userCode)).IsEmpty();
    }

    private static string Generated(string source) =>
        string.Join(
            "\n",
            GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", source))
                .RunGenerators(Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .GeneratedTrees.Select(x => x.ToString())
        );

    private static string[] Errors(string source, string userCode = "class UserCode;") =>
        [.. GeneratedCodeCompilation.Errors(source, userCode).Select(x => x.ToString())];
}
