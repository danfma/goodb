using Goodb.SourceGeneration.Ir;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 079: what a column would round is refused before anything is sent.</summary>
public sealed class SizedTypeEmitTests
{
    private const string Schema = """
        module app

        entity Product {
          id: Int @primary
          name: String(120)
          price: Decimal(18, 2)
          fee: Decimal(18, 2)?
          rate: Decimal(10, 4) @postgres::column_type("numeric(12,6)")
          free: Decimal
        }
        """;

    private const string Units = """
        mutation add_product(id: Int, name: String, price: Decimal, fee: Decimal?, rate: Decimal, free: Decimal) {
          insert Product p { p.id = id; p.name = name; p.price = price; p.fee = fee; p.rate = rate; p.free = free }
        }

        mutation add_two(id: Int, other: Int, price: Decimal) {
          with first = (insert Product p { p.id = id; p.name = "a"; p.price = price; p.rate = 1; p.free = 1 })
          insert Product q { q.id = other; q.name = "b"; q.price = price; q.rate = 1; q.free = 1 }
        }

        query cheaper(price: Decimal) { from p in Product where p.price == price select p }
        """;

    // Each way that a value of C# takes to the column, one mutation for each.
    private const string Guarded = """
        module app

        session rate: Decimal

        record NewPriced { id: Int; amount: Decimal? }

        entity Priced {
          id: Int @primary
          amount: Decimal(5, 2)?
          fee: Decimal(5, 2) @default(session.rate)
        }

        entity Source {
          id: Int @primary
          precise: Decimal(8, 4)
        }
        """;

    // The cast of an assigned value and of one that is compared has no size, so that nothing is cut or rounded.
    [Test]
    public async Task A_unique_member_with_a_size_takes_a_conflict()
    {
        const string Vouchers = """
            module app

            entity Voucher {
              id: Int @primary
              code: String(8) @unique
              left: Decimal(6, 2)
            }
            """;

        const string Redeem = """
            mutation redeem(id: Int, code: String, left: Decimal) {
              insert Voucher v matched by v.code { v.id = id; v.code = code; v.left = left }
              else update { v.left = left }
            }
            """;

        await Assert.That(Filled.Diagnostics(Vouchers, Redeem)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Vouchers, Redeem)).IsEmpty();

        var generated = Filled.Generated(Vouchers, Redeem);

        await Assert.That(generated).Contains("::varchar");
        await Assert.That(generated).DoesNotContain("::varchar(8)");
        await Assert.That(generated).Contains("Voucher.left");
    }

    // Only a 'Decimal' is held to the digits: a 'String' may be kept in a 'numeric'.
    [Test]
    public async Task A_text_in_a_number_column_is_not_held()
    {
        const string Codes = """
            module app

            entity Code {
              id: Int @primary
              value: String @postgres::column_type("numeric(10,2)")
            }
            """;

        const string Add = """
            mutation add_code(id: Int, value: String) {
              insert Code c { c.id = id; c.value = value }
            }
            """;

        await Assert.That(Filled.CompileErrors(Codes, Add)).IsEmpty();
        await Assert.That(Filled.Generated(Codes, Add)).DoesNotContain("DecimalPlaces");
    }

    [Test]
    public async Task A_part_of_a_key_is_held_to_its_places()
    {
        const string Rates = """
            module app

            entity Rate { code: Int; value: Decimal(8, 2); rules { primary(code, value) } }

            entity Charge { id: Int @primary; rate: Rate }
            """;

        const string Add = """
            mutation add_charge(id: Int, rate: Rate) {
              insert Charge c { c.id = id; c.rate = rate }
            }
            """;

        await Assert.That(Filled.CompileErrors(Rates, Add)).IsEmpty();

        await Assert
            .That(Filled.Generated(Rates, Add))
            .Contains("DecimalPlaces.Within(rate.Value, (");

        await Assert.That(Filled.Generated(Rates, Add)).Contains("\"Charge.rate.Value\"");
    }

    // A cast to a shorter type would cut a value that 'force: true' lets in.
    [Test]
    public async Task A_forced_column_of_a_uuid_is_cast_without_its_length()
    {
        const string Keys = """
            module app

            entity Key {
              id: Int @primary
              value: Uuid @postgres::column_type("varchar(8)", force: true)
            }
            """;

        const string Add = """
            mutation add_key(id: Int, value: Uuid) {
              insert Key k { k.id = id; k.value = value }
            }
            """;

        var generated = Filled.Generated(Keys, Add);

        await Assert.That(generated).Contains("::varchar");
        await Assert.That(generated).DoesNotContain("::varchar(8)");
    }

    // 'char' alone is one character, which a cast to it would cut the value to.
    [Test]
    public async Task A_forced_column_of_a_uuid_is_not_cast_to_one_character()
    {
        const string Keys = """
            module app

            entity Key { id: Int @primary; value: Uuid @postgres::column_type("char", force: true) }
            """;

        const string Add = """
            mutation add_key(id: Int, value: Uuid) {
              insert Key k { k.id = id; k.value = value }
            }
            """;

        await Assert.That(Filled.Generated(Keys, Add)).Contains("::bpchar");
    }

    // 'force' says nothing of the database, so it changes no cast.
    [Test]
    [Arguments("")]
    [Arguments(", force: true")]
    public async Task A_column_of_a_uuid_that_holds_it_is_cast_with_its_length(string force)
    {
        var keys =
            "module app; entity Key { id: Int @primary; value: Uuid "
            + $"@postgres::column_type(\"varchar(36)\"{force}) }}";

        const string Add = """
            mutation add_key(id: Int, value: Uuid) {
              insert Key k { k.id = id; k.value = value }
            }
            """;

        await Assert.That(Filled.Generated(keys, Add)).Contains("::varchar(36)");
    }

    [Test]
    public async Task The_code_compiles()
    {
        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    [Test]
    public async Task A_parameter_assigned_to_a_sized_column_is_held_to_its_places()
    {
        var generated = Filled.Generated(Schema, Units);

        await Assert
            .That(generated)
            .Contains("DecimalPlaces.Within(price, 2, \"Product.price\", \"Decimal(18, 2)\")");

        await Assert.That(generated).DoesNotContain("\"Product.free\"");
    }

    [Test]
    public async Task A_column_type_has_the_last_word_on_PostgreSQL()
    {
        var generated = Filled.Generated(Schema, Units);

        await Assert
            .That(generated)
            .Contains(
                "Dialect == global::Goodb.Abstractions.Providers.DialectId.PostgreSql ? 6 : 4), "
            );
    }

    [Test]
    public async Task A_filter_is_not_held_and_a_cast_does_not_round()
    {
        var generated = Filled.Generated(Schema, Units);

        await Assert.That(generated).Contains("::numeric");
        await Assert.That(generated).DoesNotContain("::numeric(");
        await Assert.That(generated).Contains("::varchar");
        await Assert.That(generated).DoesNotContain("::varchar(120)");
    }

    // A value that is written in a unit is known at the build, where PostgreSQL would round it without saying so.
    [Test]
    [Arguments("p.price = 1.239", true)]
    [Arguments("p.price = -1.239", true)]
    [Arguments("p.price = 1.230", false)]
    [Arguments("p.price = dear ? 1.239 : 1", true)]
    [Arguments("p.price = p.free * 1.239", false)]
    [Arguments("p.name = \"short\"", false)]
    [Arguments("p.note = \"longer\"", true)]
    [Arguments("p.free = 1.23456", false)]
    [Arguments("p.plain = 1.239", true)]
    [Arguments("p.forced = 1.239", true)]
    [Arguments("p.forced = 1.23", false)]
    public async Task A_written_value_that_does_not_fit_is_refused(
        string assignment,
        bool isRefused
    )
    {
        const string Priced = """
            module app

            entity Product {
              id: Int @primary
              name: String(120)
              note: String(5)
              is_dear: Bool
              price: Decimal(18, 2)
              plain: Decimal @postgres::column_type("numeric(10,2)")
              free: Decimal
              forced: Decimal(18, 4) @postgres::column_type("numeric(10,2)", force: true)
            }
            """;

        var change =
            $"mutation change(id: Int, dear: Bool) {{ update Product p where p.id == id && p.is_dear == dear set {{ {assignment} }} }}";

        var ids = Filled.Diagnostics(Priced, change).Select(x => x[..6]);

        await Assert.That(string.Join(",", ids)).IsEqualTo(isRefused ? "ORM570" : string.Empty);
    }

    // 083: 'same' copies the assignment into the other side; ORM570 must still be reported once.
    [Test]
    [Arguments(
        "mutation upsert(id: Int) { insert Product p matched by p.id { p.id = id; p.price = 1.239 } else update same }"
    )]
    [Arguments(
        "mutation upsert(id: Int) { update Product p matched by p.id == id { p.price = 1.239 } else insert same }"
    )]
    public async Task A_written_value_in_same_upsert_is_refused_once(string unit)
    {
        const string Priced = """
            module app

            entity Product {
              id: Int @primary
              price: Decimal(18, 2)
            }
            """;

        var ids = Filled.Diagnostics(Priced, unit).Select(x => x[..6]).ToList();

        await Assert.That(ids).IsEquivalentTo(["ORM570"]);
    }

    // 077: PostgreSQL alone keeps sized types and decimal guards while omitting SQLite DDL and checks.
    [Test]
    public async Task Sized_types_under_PostgreSql_alone_emit_no_sqlite_ddl_and_keep_guards()
    {
        const string Source = """
            module app

            entity Product {
              id: Int @primary
              name: String(120)
              price: Decimal(18, 2)
              count: Int @postgres::column_type("smallint", force: true)
            }

            mutation add_product(id: Int, name: String, price: Decimal, count: Int) {
              insert Product p { p.id = id; p.name = name; p.price = price; p.count = count }
            }
            """;

        var result = GeneratorTestHarness
            .CreateUntrackedDriver(
                new Dictionary<string, string> { [TestOptionsProvider.Databases] = "PostgreSql" },
                new TestAdditionalText("schema/app.goql", Source)
            )
            .RunGenerators(CSharpCompilation.Create("SizedPostgreSqlAlone"))
            .GetRunResult();

        await Assert.That(result.Diagnostics).IsEmpty();

        var binding = result
            .GeneratedTrees.Select(x => x.GetText().ToString())
            .Single(x => x.Contains("CreateTableSql", StringComparison.Ordinal));

        var commands = result
            .GeneratedTrees.Select(x => x.GetText().ToString())
            .Single(x => x.Contains("class AppCommands", StringComparison.Ordinal));

        await Assert.That(binding).Contains("varchar(120)");
        await Assert.That(binding).Contains("numeric(18,2)");
        await Assert.That(binding).DoesNotContain("DialectId.Sqlite");
        await Assert.That(binding).DoesNotContain("product_name_size");
        await Assert.That(binding).DoesNotContain("product_price_size");

        await Assert
            .That(commands)
            .Contains("DecimalPlaces.Within(price, 2, \"Product.price\", \"Decimal(18, 2)\")");

        await Assert.That(commands).DoesNotContain("DialectId.Sqlite");
    }

    [Test]
    [Arguments(
        "insert Priced p { p.id = id; p.amount = yes ? value : other }",
        "Within(value,",
        "Within(other,"
    )]
    [Arguments(
        "insert Priced p { p.id = id; p.amount = missing ?? other }",
        "Within(missing,",
        "Within(other,"
    )]
    [Arguments(
        "update Priced p where p.id == id set { p.amount ??= value }",
        "Within(value,",
        "\"Priced.amount\""
    )]
    [Arguments(
        "insert Priced p { p.id = id; p.amount = yes ? (missing ?? other) : value }",
        "Within(missing,",
        "Within(other,"
    )]
    [Arguments(
        "insert Priced p { p.id = id; p.amount = session.rate }",
        "Within(__appSessionValues.Rate,",
        "\"Priced.amount\""
    )]
    [Arguments(
        "update Priced p where p.id == id set { p.amount = session.rate }",
        "Within(__appSessionValues.Rate,",
        "\"Priced.amount\""
    )]
    [Arguments(
        "insert Priced p { p.id = id }",
        "Within(__appSessionValues.Rate,",
        "\"Priced.fee\""
    )]
    public async Task Every_value_of_the_caller_that_may_be_stored_is_held(
        string statement,
        string first,
        string second
    )
    {
        var unit =
            "mutation write(id: Int, yes: Bool, value: Decimal, missing: Decimal?, other: Decimal) { "
            + statement
            + " }";

        await Assert.That(Filled.CompileErrors(Guarded, unit)).IsEmpty();

        var generated = Filled.Generated(Guarded, unit);

        await Assert.That(generated).Contains("DecimalPlaces." + first);
        await Assert.That(generated).Contains(second);
    }

    // What C# holds of an earlier statement is looked at before the statement that sends it (070).
    [Test]
    public async Task A_binding_is_held_and_forbids_the_commit()
    {
        var unit =
            "mutation copy(id: Int) { with read = (update Source s where s.id == id set { s.id = id } "
            + "returning one s.precise); "
            + "update Priced p where p.id == id set { p.amount = read } }";

        await Assert.That(Filled.CompileErrors(Guarded, unit)).IsEmpty();

        var generated = Filled.Generated(Guarded, unit);

        await Assert
            .That(generated)
            .Contains("_ = global::Goodb.Abstractions.Mapping.DecimalPlaces.Within(read,");

        await Assert.That(generated).Contains("ForbidCommit();");
    }

    // A list in the order of its items is bound by other code than a statement of one row.
    [Test]
    public async Task An_ordered_insert_from_a_list_holds_what_every_row_takes()
    {
        const string Add = """
            mutation add_all(rows: List<NewPriced>, other: Decimal) {
              insert Priced p from row in rows { p.id = row.id; p.amount = row.amount ?? other }
              returning p order by row
            }
            """;

        await Assert.That(Filled.CompileErrors(Guarded, Add)).IsEmpty();

        var generated = Filled.Generated(Guarded, Add);

        await Assert
            .That(generated)
            .Contains("_ = global::Goodb.Abstractions.Mapping.DecimalPlaces.Within(other,");

        await Assert
            .That(generated)
            .Contains(
                "_ = global::Goodb.Abstractions.Mapping.DecimalPlaces.Within(__appSessionValues.Rate,"
            );

        await Assert
            .That(generated)
            .Contains("_ = global::Goodb.Abstractions.Mapping.DecimalPlaces.Within(__item.Amount,");
    }

    // A part of a key, the update of a conflict and a list after a binding reach the column by other code.
    [Test]
    [Arguments(
        "mutation write(id: Int) { with read = (insert Rate r { r.code = id; r.value = 1 }); "
            + "insert Charge c { c.id = id; c.rate = read } }",
        "_ = global::Goodb.Abstractions.Mapping.DecimalPlaces.Within(read.Value,"
    )]
    [Arguments(
        "mutation write(id: Int, given: Decimal?) { insert Priced p matched by p.id { p.id = id; p.amount = 1 } "
            + "else update { p.amount = given ?? session.rate } }",
        "DecimalPlaces.Within(__appSessionValues.Rate, 2, \"Priced.amount\""
    )]
    [Arguments(
        "mutation write(rows: List<NewPriced>) { with read = (update Source s where s.id == 1 set { s.id = 1 } "
            + "returning one s.precise); insert Priced p from row in rows { p.id = row.id; p.amount = read } }",
        "_ = global::Goodb.Abstractions.Mapping.DecimalPlaces.Within(read,"
    )]
    public async Task Other_statements_hold_their_values_too(string unit, string held)
    {
        const string Keyed = """

            entity Rate { code: Int; value: Decimal(8, 2); rules { primary(code, value) } }

            entity Charge { id: Int @primary; rate: Rate }
            """;

        await Assert.That(Filled.Diagnostics(Guarded + Keyed, unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Guarded + Keyed, unit)).IsEmpty();
        await Assert.That(Filled.Generated(Guarded + Keyed, unit)).Contains(held);
    }

    // A new way to bind a value has to say here what holds it to the digits of its column.
    [Test]
    public async Task Every_way_that_a_value_is_bound_is_told_about_the_limit()
    {
        var ways = typeof(SqlInput)
            .Assembly.GetTypes()
            .Where(x => !x.IsAbstract && x.IsSubclassOf(typeof(SqlInput)))
            .Where(x => !x.IsSubclassOf(typeof(ConstantInput)))
            .ToList();

        // Values of C#, each held by the limit of its column.
        var held = ways.Where(x => x.IsSubclassOf(typeof(LimitableInput))).Select(x => x.Name);

        // The columns of the rows of a list have limits of their own; the others only wrap a value for a collection in
        // one column, which takes no size, or only say whether one is there.
        var told = ways.Where(x => !x.IsSubclassOf(typeof(LimitableInput))).Select(x => x.Name);

        await Assert
            .That(held)
            .IsEquivalentTo([nameof(ParameterInput), nameof(BindingInput), nameof(SessionInput)]);

        await Assert
            .That(told)
            .IsEquivalentTo([
                nameof(RowColumnInput),
                nameof(ElementInput),
                nameof(MapKeyInput),
                nameof(MapValueInput),
                nameof(PresenceInput),
            ]);
    }

    // 062: typed parameters and results of functions follow the column type table and force: true, and casts strip sizes.
    [Test]
    public async Task Typed_function_parameters_follow_column_type_rules_and_strip_cast_sizes()
    {
        const string Valid = """
            module app

            function norm(code: String @postgres::column_type("varchar(8)"), n: Int @postgres::column_type("smallint", force: true)): Int @postgres::column_type("bigint") = postgres::"app.norm"

            entity Item {
              id: Int @primary
              code: String(8)
              n: Int
            }

            query matching(code: String, n: Int) {
              from i in Item
              where norm(i.code, i.n) == norm(code, n)
              select i
            }
            """;

        await Assert.That(Filled.Diagnostics(Valid)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Valid, "")).IsEmpty();

        var generated = Filled.Generated(Valid, "");

        await Assert.That(generated).Contains("\"app\".\"norm\"(\"code\", \"n\"::smallint)");
        await Assert.That(generated).Contains("$1::varchar");
        await Assert.That(generated).DoesNotContain("$1::varchar(8)");
        await Assert.That(generated).Contains("$2::smallint");

        const string Refused = """
            module app

            function narrow(n: Int @postgres::column_type("smallint")): Int = postgres::"app.narrow"
            function sized(code: String(8)): String = postgres::"app.sized"
            """;

        var ids = Filled.Diagnostics(Refused).Select(x => x[..6]).ToList();

        await Assert.That(ids).IsEquivalentTo(["ORM393", "ORM569"]);
    }

    // 049/055: a record in another file holding a sized scalar and a composite decimal key keeps decimal guards.
    [Test]
    public async Task Cross_file_record_with_sized_scalar_and_composite_decimal_key_keeps_guards()
    {
        const string Shared = """
            module shared

            scalar Money extending Decimal(7, 2)

            entity Band {
              kind: Int
              top: Decimal(4, 1)

              rules {
                primary(kind, top)
              }
            }
            """;

        const string App = """
            module app

            record Input {
              id: Int
              price: shared.Money
              band: shared.Band
            }

            entity Entry {
              id: Int @primary
              price: Decimal(7, 2)
              band: shared.Band
            }

            mutation add_entry(row: Input) {
              insert Entry e { e.id = row.id; e.price = row.price; e.band = row.band }
            }
            """;

        var files = new[] { ("schema/shared.goql", Shared), ("schema/app.goql", App) };

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();

        var generated = Filled.GeneratedOfSchemas(files);

        await Assert.That(generated).Contains("Entry.price");
        await Assert.That(generated).Contains("Entry.band.Top");
    }
}
