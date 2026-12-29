using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// 'String(n)', 'Decimal(p, s)' and '@postgres::column_type' over every type (079).
public sealed class SizedTypeTests
{
    [Test]
    [Arguments("String(120)", "varchar(120)")]
    [Arguments("String ( 1 )", "varchar(1)")]
    [Arguments("String(10485760)", "varchar(10485760)")]
    [Arguments("Decimal(18, 2)", "numeric(18,2)")]
    [Arguments("Decimal(28,28)", "numeric(28,28)")]
    [Arguments("Decimal(1,0)", "numeric(1,0)")]
    public async Task A_size_is_the_type_of_the_column(string type, string column)
    {
        var schema = Read(Member(type));

        await Assert.That(Ids(schema)).IsEqualTo("");
        await Assert.That(ColumnTypeOf(schema)).IsEqualTo(column);
    }

    [Test]
    [Arguments("String", "Decimal")]
    public async Task Without_a_size_the_column_is_of_the_type_of_the_database(
        string text,
        string number
    )
    {
        var schema = Read(
            $"module d; entity E {{ id: Int @primary; a: {text}; b: {number}? @min(0); }}"
        );

        await Assert.That(Ids(schema)).IsEqualTo("");
        await Assert.That(ColumnTypeOf(schema)).IsNull();
    }

    [Test]
    public async Task A_scalar_an_alias_and_a_key_pass_their_size_on()
    {
        var schema = Read(
            "module d; scalar Code extending String(8); alias Money = Decimal(18, 2); "
                + "entity E { id: Code @primary; a: Money; } entity F { id: Int @primary; e: E; }"
        );

        await Assert.That(Ids(schema)).IsEqualTo("");

        var columns = DatabaseLowering
            .Lower([schema], NamingConvention.SnakeCase)
            .Tables.SelectMany(x => x.Columns.Select(c => (Table: x.Table.Name, Column: c)))
            .ToDictionary(x => $"{x.Table}.{x.Column.Name}", x => x.Column.ColumnType?.Sql);

        await Assert.That(columns["e.id"]).IsEqualTo("varchar(8)");
        await Assert.That(columns["e.a"]).IsEqualTo("numeric(18,2)");
        await Assert.That(columns["f.e_id"]).IsEqualTo("varchar(8)");
    }

    [Test]
    [Arguments("String(0)", "ORM568")]
    [Arguments("String(10485761)", "ORM568")]
    [Arguments("String(1, 2)", "ORM568")]
    [Arguments("String()", "ORM568")]
    [Arguments("String(a)", "ORM568")]
    [Arguments("Decimal(18)", "ORM568")]
    [Arguments("Decimal(0, 0)", "ORM568")]
    [Arguments("Decimal(29, 0)", "ORM568")]
    [Arguments("Decimal(4, 5)", "ORM568")]
    [Arguments("Int(4)", "ORM569")]
    [Arguments("Bytes(16)", "ORM569")]
    [Arguments("Set<String(4)>", "ORM569")]
    public async Task A_size_that_cannot_be_is_refused(string type, string id)
    {
        var schema = Read(Member(type));

        await Assert.That(Ids(schema)).IsEqualTo(id);
    }

    // A collection with a table (048) too: the size would be left out without a word.
    [Test]
    [Arguments("Set<Code>")]
    [Arguments("List<Money>")]
    [Arguments("Map<Code, Int>")]
    [Arguments("Map<Int, String(4)>")]
    public async Task A_value_of_a_collection_has_no_size(string type)
    {
        foreach (var options in new[] { string.Empty, "(table: \"e_values\")" })
        {
            var schema = Read(
                "module d; scalar Code extending String(8); alias Money = Decimal(18, 2); "
                    + $"entity E {{ id: Int @primary; a: {type}{options}; }}"
            );

            await Assert.That(Ids(schema)).IsEqualTo("ORM569");
        }
    }

    [Test]
    public async Task A_member_of_a_record_has_the_size_of_its_column()
    {
        var schema = Read(
            "module d; scalar Code extending String(8); "
                + "record Line { code: Code; price: Decimal(5, 2)?; } "
                + "entity E { id: Int @primary; lines: List<Line>(table: \"e_lines\"); }"
        );

        await Assert.That(Ids(schema)).IsEqualTo("");

        var lines = DatabaseLowering
            .Lower([schema], NamingConvention.SnakeCase)
            .Tables.Single(x => x.Table.Name == "e_lines");

        await Assert
            .That(string.Join(",", lines.Columns.Select(x => x.ColumnType?.Sql).OfType<string>()))
            .IsEqualTo("varchar(8),numeric(5,2)");

        await Assert.That((lines.TableConstraints ?? []).Count(x => x.IsOfSize)).IsEqualTo(2);
    }

    [Test]
    public async Task A_member_of_a_sized_scalar_takes_no_size_of_its_own()
    {
        var schema = Read(
            "module d; scalar Code extending String(8); entity E { id: Int @primary; a: Code(9); }"
        );

        await Assert.That(Ids(schema)).IsEqualTo("ORM569");
    }

    [Test]
    [Arguments("String(120)", "varchar(11)")]
    [Arguments("Decimal(18, 2)", "numeric(10,2)")]
    [Arguments("Decimal(18, 2)", "numeric(18,1)")]
    [Arguments("String @max_length(200)", "varchar(11)")]
    [Arguments("String @length(1, 200)", "varchar(11)")]
    [Arguments("String @min_length(12)", "varchar(11)")]
    [Arguments("Int", "smallint")]
    [Arguments("Long", "integer")]
    [Arguments("Decimal", "text")]
    [Arguments("Double", "real")]
    [Arguments("DateTime", "timestamp")]
    [Arguments("Json", "json")]
    [Arguments("Char", "char(1)")]
    [Arguments("Char", "char(2)")]
    [Arguments("Uuid", "citext")]
    public async Task A_column_that_does_not_hold_what_the_type_promises_is_refused(
        string type,
        string column
    )
    {
        var schema = Read(Member($"{type} @postgres::column_type(\"{column}\")"));

        await Assert.That(Ids(schema)).IsEqualTo("ORM393");
    }

    [Test]
    [Arguments("String(120)", "text")]
    [Arguments("String(11)", "varchar(120)")]
    [Arguments("String", "varchar(11)")]
    [Arguments("String @max_length(11)", "varchar(11)")]
    [Arguments("Decimal(10, 4)", "numeric(12,6)")]
    [Arguments("Decimal(18, 2)", "numeric")]
    [Arguments("Decimal", "numeric(12,6)")]
    [Arguments("Short", "int4")]
    [Arguments("Byte", "smallint")]
    [Arguments("Int", "bigint")]
    [Arguments("Long", "numeric")]
    [Arguments("Float", "float8")]
    [Arguments("Char", "varchar(1)")]
    [Arguments("Bool", "bool")]
    [Arguments("DateTime", "timestamptz")]
    [Arguments("Bytes", "bytea")]
    public async Task A_column_that_holds_what_the_type_promises_wins(string type, string column)
    {
        var schema = Read(Member($"{type} @postgres::column_type(\"{column}\")"));

        await Assert.That(Ids(schema)).IsEqualTo("");
        await Assert.That(ColumnTypeOf(schema)).IsEqualTo(column);
    }

    [Test]
    [Arguments("Decimal", "text")]
    [Arguments("Int", "smallint")]
    [Arguments("String(120)", "varchar(11)")]
    public async Task Force_skips_the_table_of_types(string type, string column)
    {
        var schema = Read(Member($"{type} @postgres::column_type(\"{column}\", force: true)"));

        await Assert.That(Ids(schema)).IsEqualTo("");
        await Assert.That(ColumnTypeOf(schema)).IsEqualTo(column);
    }

    [Test]
    public async Task Force_false_is_as_if_it_were_not_there()
    {
        var schema = Read(Member("Int @postgres::column_type(\"smallint\", force: false)"));

        await Assert.That(Ids(schema)).IsEqualTo("ORM393");
    }

    [Test]
    public async Task Force_does_not_skip_a_value_that_the_column_would_round()
    {
        const string forced = "@postgres::column_type(\"numeric(18,2)\", force: true)";

        await Assert
            .That(Ids(Read(Member($"Decimal(18, 4) @default(1.2345) {forced}"))))
            .IsEqualTo("ORM570");

        await Assert.That(Ids(Read(Member($"Decimal(18, 4) @default(1.23) {forced}")))).IsEmpty();
    }

    // They are other names of 'char'.
    [Test]
    [Arguments("character(36)", "")]
    [Arguments("bpchar(36)", "")]
    [Arguments("character(35)", "ORM393")]
    [Arguments("bpchar", "ORM393")]
    public async Task A_uuid_takes_every_name_of_char(string column, string ids)
    {
        var schema = Read(Member($"Uuid @postgres::column_type(\"{column}\")"));

        await Assert.That(Ids(schema)).IsEqualTo(ids);
    }

    [Test]
    public async Task Force_does_not_skip_the_reading_of_the_text()
    {
        var schema = Read(Member("Int @postgres::column_type(\"int; x\", force: true)"));

        await Assert.That(Ids(schema)).IsEqualTo("ORM392");
    }

    [Test]
    public async Task A_length_of_one_number_is_refused_with_the_ways_out()
    {
        var schema = Read(Member("String @length(8)"));

        await Assert.That(Ids(schema)).IsEqualTo("ORM118");

        var message = schema.Diagnostics.Single().Message;

        await Assert.That(message).Contains("String(8)");
        await Assert.That(message).Contains("@max_length(8)");
        await Assert.That(message).Contains("@length(8, 8)");
    }

    [Test]
    [Arguments("String(120) @max_length(120)")]
    [Arguments("String(120) @max_length(121)")]
    [Arguments("String(8) @min_length(9)")]
    [Arguments("String(8) @length(1, 8)")]
    [Arguments("String(8) @length(9, 10)")]
    [Arguments("String(2) @one_of(\"ab\", \"abc\")")]
    [Arguments("String(2) @default(\"abc\")")]
    [Arguments("Decimal(5, 2) @max(1000)")]
    [Arguments("Decimal(5, 2) @min(0.001)")]
    [Arguments("Decimal(5, 2) @default(1.001)")]
    public async Task A_rule_that_the_size_makes_useless_or_impossible_is_refused(string type)
    {
        var schema = Read(Member(type));

        await Assert.That(Ids(schema)).IsEqualTo("ORM570");
    }

    [Test]
    [Arguments("String(120) @max_length(119)")]
    [Arguments("String(8) @min_length(8)")]
    [Arguments("String(8) @length(2, 4)")]
    [Arguments("String(8) @length(8, 8)")]
    [Arguments("Decimal(5, 2) @min(0) @max(999.99)")]
    [Arguments("Decimal(5, 2) @default(1.500)")]
    public async Task A_rule_within_the_size_stands(string type)
    {
        var schema = Read(Member(type));

        await Assert.That(Ids(schema)).IsEqualTo("");
    }

    [Test]
    public async Task SQLite_holds_a_size_with_a_check_of_its_own()
    {
        var table = LoweredSchemas.TableOf(
            "module d; entity E { id: Int @primary; a: String(8); b: Decimal(5, 2); }"
        );

        var checks = table.TableConstraints!.Where(x => x.Kind == ConstraintIrKind.Check).ToList();

        await Assert
            .That(string.Join(",", checks.Select(x => x.Name)))
            .IsEqualTo("e_a_size,e_b_size");

        await Assert.That(checks.All(x => x.Database == DatabaseName.Sqlite)).IsTrue();
    }

    [Test]
    [Arguments("String")]
    [Arguments("String(8)")]
    [Arguments("String @postgres::column_type(\"varchar(8)\")")]
    public async Task A_value_that_one_of_does_not_list_is_known_of_a_text_of_any_size(string type)
    {
        var schema = Read(Member($"{type} @one_of(\"ab\", \"cd\")"));
        var member = schema.Entities[0].Properties.Single(x => x.Name == "a");

        // A column type that is written may compare otherwise, as 'citext' does, and then the build cannot tell.
        var isKnown = !type.Contains("column_type");

        await Assert.That(ListedValues.Refusal(member, "xy") is not null).IsEqualTo(isKnown);
    }

    // A column that a key and a member share has one type, so one size.
    [Test]
    [Arguments("String(8)", "String(8)", "")]
    [Arguments("String(8)", "String(9)", "ORM394")]
    [Arguments("String", "String(8)", "ORM394")]
    [Arguments("Decimal(10, 2)", "Decimal(10, 3)", "ORM394")]
    public async Task A_shared_part_of_a_composite_reference_has_one_size(
        string ofKey,
        string ofMember,
        string ids
    )
    {
        var schema = Read(
            $"module d; entity Student {{ code: {ofKey}; id: Int; rules {{ primary(code, id); }} }} "
                + $"entity Enrollment {{ id: Int @primary; code: {ofMember}; student: Student by (code shared, id); }}"
        );

        await Assert.That(Ids(schema)).IsEqualTo(ids);
    }

    [Test]
    [Arguments("varchar(8)", "")]
    [Arguments("varchar(12)", "")]
    [Arguments("text", "")]
    [Arguments("varchar(7)", "ORM393")]
    public async Task The_column_type_of_a_member_replaces_the_size_of_its_scalar(
        string columnType,
        string ids
    )
    {
        var schema = Read(
            "module d; scalar Code extending String(8); "
                + $"entity E {{ id: Int @primary; a: Code @postgres::column_type(\"{columnType}\"); }}"
        );

        await Assert.That(Ids(schema)).IsEqualTo(ids);

        if (ids.Length == 0)
        {
            await Assert.That(ColumnTypeOf(schema)).IsEqualTo(columnType);
        }
    }

    [Test]
    public async Task A_trait_passes_its_size_to_the_entities_that_extend_it()
    {
        var table = LoweredSchemas.TableOf(
            "module d; trait Named { name: String(40); } "
                + "entity E extending Named { id: Int @primary; }"
        );

        await Assert
            .That(table.Columns.Single(x => x.Name == "name").ColumnType?.Sql)
            .IsEqualTo("varchar(40)");
    }

    [Test]
    public async Task A_length_of_one_number_of_a_scalar_is_refused_once()
    {
        var schema = Read(
            "module d; scalar Code extending String @length(8); "
                + "entity E { id: Int @primary; a: Code; b: Code; }"
        );

        await Assert.That(schema.Diagnostics.Count(x => x.Descriptor.Id == "ORM118")).IsEqualTo(1);
    }

    // numeric(p, s) with s > p holds values strictly below 10^(p - s) (negative exponent).
    [Test]
    [Arguments("0.1", "ORM570")]
    [Arguments("0.001", "ORM570")]
    [Arguments("0.00099", "")]
    [Arguments("0", "")]
    [Arguments("0.000999", "ORM570")]
    public async Task A_default_against_a_numeric_with_scale_over_precision_is_checked(
        string literal,
        string ids
    )
    {
        var schema = Read(
            $"module d; entity E {{ id: Int @primary; a: Decimal @postgres::column_type(\"numeric(2,5)\") @default({literal}); }}"
        );

        await Assert.That(Ids(schema)).IsEqualTo(ids);
    }

    // A rule on a scalar that conflicts with its own size or column type is reported once on the scalar, even if unused.
    [Test]
    [Arguments("module d; scalar Code extending String(8) @max_length(8);", "ORM570", 1)]
    [Arguments(
        "module d; scalar Code extending String(8) @max_length(8); entity E { id: Int @primary; a: Code; b: Code; }",
        "ORM570",
        1
    )]
    [Arguments(
        "module d; scalar Code extending String @postgres::column_type(\"varchar(8)\") @max_length(20);",
        "ORM393",
        1
    )]
    [Arguments(
        "module d; scalar Code extending String @max_length(20); entity E { id: Int @primary; a: Code @postgres::column_type(\"varchar(8)\"); }",
        "ORM393",
        1
    )]
    public async Task A_rule_against_a_scalar_size_or_column_is_refused_once(
        string text,
        string id,
        int count
    )
    {
        var schema = Read(text);

        await Assert.That(schema.Diagnostics.Count(x => x.Descriptor.Id == id)).IsEqualTo(count);
    }

    [Test]
    public async Task A_member_column_tighter_than_an_inherited_scalar_rule_reports_on_the_member()
    {
        var schema = Read(
            "module d;\n"
                + "scalar Code extending String @max_length(20);\n"
                + "entity E {\n"
                + "  id: Int @primary;\n"
                + "  a: Code @postgres::column_type(\"varchar(8)\");\n"
                + "}\n"
        );

        var diagnostic = schema.Diagnostics.Single();

        await Assert.That(diagnostic.Descriptor.Id).IsEqualTo("ORM393");
        await Assert.That(diagnostic.Location?.LineSpan.Start.Line).IsEqualTo(4);
    }

    [Test]
    [Arguments("x: Map<String(8), Int>")]
    [Arguments("x: String()")]
    public async Task A_parameter_with_a_size_or_sized_map_key_is_refused_with_ORM569(
        string parameter
    )
    {
        var parsed = UnitParser.Parse(
            "schema/app.goql",
            $"module d; entity E {{ id: Int @primary; }} mutation m({parameter}) {{ delete E e where e.id == 1 }}",
            ModuleNames.None
        );

        await Assert
            .That(parsed.Diagnostics.Select(x => x.Descriptor.Id))
            .IsEquivalentTo(["ORM569"]);
    }

    private static string Member(string type) =>
        $"module d; entity E {{ id: Int @primary; a: {type}; }}";

    private static SchemaModel Read(string text) =>
        SchemaReader.Read("schema/app.goql", text, NamingConvention.SnakeCase);

    private static string Ids(SchemaModel schema) =>
        string.Join(",", schema.Diagnostics.Select(x => x.Descriptor.Id).Distinct());

    private static string? ColumnTypeOf(SchemaModel schema) =>
        schema.Entities[0].Properties.Single(x => x.Name == "a").ColumnType?.Sql;
}
