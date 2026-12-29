using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// One test for each rule of 031 "The check the design stands on" about what the database folds.
public sealed class FoldingTests
{
    [Test]
    public async Task A_unique_over_the_columns_of_the_key_adds_nothing()
    {
        var table = LoweredSchemas.TableOf(
            "module app; entity E { id: Int @primary @unique; a: Int; }"
        );

        await Assert.That(Constraints(table)).IsEqualTo("");
        await Assert.That(table.Columns[0].PrimaryKey).IsTrue();
    }

    [Test]
    public async Task The_key_of_a_member_takes_the_name_of_the_unique_over_it()
    {
        var table = LoweredSchemas.TableOf(
            """module app; entity E { id: Int @primary @unique(name: "e_id"); }"""
        );

        await Assert.That(Constraints(table)).IsEqualTo("PrimaryKey e_id");
        await Assert.That(table.Columns[0].PrimaryKey).IsFalse();
    }

    [Test]
    public async Task Two_constraints_of_one_derived_name_that_say_the_same_are_one()
    {
        var table = LoweredSchemas.TableOf(
            "module app; entity E { id: Int @primary; a: Int; b: Int; rules { check(a > b); check(a > b); } }"
        );

        await Assert.That(Constraints(table)).IsEqualTo("Check e_check");
    }

    [Test]
    public async Task Several_unique_over_the_same_columns_all_stay_in_the_table()
    {
        var table = Uniques();

        await Assert
            .That(Constraints(table))
            .IsEqualTo(
                "Unique of_member,Unique of_b,Unique first,Unique second,Unique other_order"
            );
    }

    [Test]
    public async Task PostgreSql_keeps_the_first_unique_of_the_same_columns_in_the_same_order()
    {
        var kept = FoldedConstraints.KeptByPostgreSql(Uniques());

        // Members come before the entity, whatever the order of the declarations.
        await Assert
            .That(string.Join(",", kept.Select(x => x.Name)))
            .IsEqualTo("of_member,of_b,first,other_order");
    }

    private static CreateTableStatement Uniques() =>
        LoweredSchemas.TableOf(
            """
            module app;
                        entity E {
              id: Int @primary;
              a: Int @unique(name: "of_member");
              b: Int @unique(name: "of_b");

              rules {
                unique(a, b, name: "first");
                unique(a, b, name: "second");
                unique(b, a, name: "other_order");
              }
            }
            """
        );

    private static string Constraints(CreateTableStatement table) =>
        string.Join(",", (table.TableConstraints ?? []).Select(x => $"{x.Kind} {x.Name}"));
}
