using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// '@postgres::column_type' (044).
public sealed class ColumnTypeAnnotationTests
{
    [Test]
    [Arguments("uuid")]
    [Arguments("text")]
    [Arguments("varchar")]
    [Arguments("varchar(36)")]
    [Arguments("varchar(200)")]
    [Arguments("char(36)")]
    public async Task A_uuid_is_kept_in_the_types_that_hold_its_text(string type)
    {
        var schema = Read(Member("Uuid", type));

        await Assert.That(Ids(schema)).IsEqualTo("");
        await Assert.That(ColumnTypeOf(schema)).IsEqualTo(type);
    }

    [Test]
    [Arguments("public.citext", "public.citext")]
    [Arguments("VarChar ( 8 )", "varchar(8)")]
    [Arguments("numeric(10, 2)", "numeric(10,2)")]
    public async Task A_string_takes_any_type(string written, string kept)
    {
        var schema = Read(Member("String", written));

        await Assert.That(Ids(schema)).IsEqualTo("");
        await Assert.That(ColumnTypeOf(schema)).IsEqualTo(kept);
    }

    [Test]
    [Arguments("Uuid", "varchar(35)")]
    [Arguments("Uuid", "char")]
    [Arguments("Uuid", "char(37)")]
    [Arguments("Uuid", "citext")]
    [Arguments("Uuid", "uuid(1)")]
    [Arguments("Decimal", "text")]
    [Arguments("Int", "smallint")]
    public async Task A_type_that_does_not_keep_the_values_is_refused(string dslType, string type)
    {
        var schema = Read(Member(dslType, type));

        await Assert.That(Ids(schema)).IsEqualTo("ORM393");
        await Assert.That(ColumnTypeOf(schema)).IsNull();
    }

    [Test]
    [Arguments("")]
    [Arguments("text[]")]
    [Arguments("double precision")]
    [Arguments("text); DROP TABLE e; --")]
    [Arguments("a.b.c")]
    [Arguments("varchar(1,2,3)")]
    public async Task A_text_that_is_no_type_name_is_refused(string type)
    {
        var schema = Read(Member("String", type));

        await Assert.That(Ids(schema)).IsEqualTo("ORM392");
    }

    [Test]
    public async Task The_database_has_to_be_said()
    {
        var schema = Read(
            "module d; entity E { id: Int @primary; a: String @column_type(\"citext\"); }"
        );

        await Assert.That(Ids(schema)).IsEqualTo("ORM390");
        await Assert
            .That(schema.Diagnostics.Single().Message)
            .Contains("@postgres::column_type(\"citext\")");
    }

    [Test]
    public async Task Sqlite_is_refused()
    {
        var schema = Read(
            "module d; entity E { id: Int @primary; a: String @sqlite::column_type(\"text\"); }"
        );

        await Assert.That(Ids(schema)).IsEqualTo("ORM391");
    }

    [Test]
    public async Task A_member_takes_the_type_of_its_scalar_and_may_not_say_another()
    {
        const string Scalar =
            "module d; scalar S extending String @postgres::column_type(\"inet\"); ";

        var taken = Read(Scalar + "entity E { id: Int @primary; a: S; }");

        var repeated = Read(
            Scalar + "entity E { id: Int @primary; a: S @postgres::column_type(\"inet\"); }"
        );

        var other = Read(
            Scalar + "entity E { id: Int @primary; a: S @postgres::column_type(\"cidr\"); }"
        );

        await Assert.That(Ids(taken)).IsEqualTo("");
        await Assert.That(ColumnTypeOf(taken)).IsEqualTo("inet");
        await Assert.That(Ids(repeated)).IsEqualTo("");
        await Assert.That(Ids(other)).IsEqualTo("ORM394");
    }

    [Test]
    public async Task A_collection_of_values_of_such_a_scalar_is_refused()
    {
        var schema = Read(
            "module d; scalar S extending String @postgres::column_type(\"inet\"); "
                + "entity E { id: Int @primary; a: Set<S>; }"
        );

        await Assert.That(Ids(schema)).IsEqualTo("ORM393");
    }

    [Test]
    [Arguments("", "@postgres::column_type(\"text\")", "ORM394")]
    [Arguments("@postgres::column_type(\"text\")", "", "ORM394")]
    [Arguments("@postgres::column_type(\"text\")", "@postgres::column_type(\"text\")", "")]
    public async Task A_shared_column_has_one_type(string ofPart, string ofMember, string ids)
    {
        var schema = Read(
            $"module d; entity Student {{ tenant: Uuid {ofPart}; id: Int; rules {{ primary(tenant, id); }} }} "
                + $"entity Enrollment {{ id: Int @primary; tenant: Uuid {ofMember}; "
                + "student: Student by (tenant shared, id); }"
        );

        await Assert.That(Ids(schema)).IsEqualTo(ids);
    }

    private static string Member(string dslType, string type) =>
        $"module d; entity E {{ id: Int @primary; a: {dslType} @postgres::column_type(\"{type}\"); }}";

    private static string? ColumnTypeOf(SchemaModel schema) =>
        schema.Entities.Single().Properties.Single(x => x.Name == "a").ColumnType?.Sql;

    private static SchemaModel Read(string text) =>
        SchemaReader.Read("schema.goql", text, NamingConvention.SnakeCase);

    private static string Ids(SchemaModel schema) =>
        string.Concat(schema.Diagnostics.Select(x => x.Descriptor.Id).Order());
}
