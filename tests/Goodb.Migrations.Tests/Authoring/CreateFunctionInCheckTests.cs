using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>Feature 124: what <c>create</c> writes of a check that calls a function of a text.</summary>
public sealed class CreateFunctionInCheckTests
{
    private const string Lower = "function lower(value: String): String = \"lower\"";

    private const string OfMember = "name: String @check({0}(name) == name)";

    private const string OfRules =
        "name: String; rules { check({0}(name) == code, name: \"low\") }";

    private const string OfScalar = "name: Folded";

    private const string Scalar = "scalar Folded extending String @check(lower(name) == name)";

    [Test]
    [Arguments(OfMember, "", "@check(lower(name) == name)")]
    [Arguments(OfRules, "", "check(lower(name) == code, name: \"low\")")]
    [Arguments(OfScalar, Scalar, "check(lower(name) == name")]
    public async Task A_second_create_writes_nothing(string members, string before, string written)
    {
        var schema = Schema(before, members, "lower");
        var first = Created([], schema);

        await Assert.That(first).Contains(written);
        await Assert.That(Created([first], schema)).IsEmpty();
    }

    // 'std.' is not another check, and the migration keeps the meaning that the schema gave it.
    [Test]
    [Arguments(OfMember, "@check(std.lower(name) == name)")]
    [Arguments(OfRules, "check(std.lower(name) == code, name: \"low\")")]
    public async Task Beside_a_function_of_the_module_by_the_name_it_says_std(
        string members,
        string written
    )
    {
        var schema = Schema(Lower, members, "std.lower");
        var first = Created([], schema);

        await Assert.That(first).Contains(written);
        await Assert.That(Created([first], schema)).IsEmpty();
    }

    // The function went from the schema, and a call by the name alone is that of the language while the migrations still
    // have it.
    [Test]
    [Arguments(OfMember, "@check(std.lower(name) == name)")]
    [Arguments(OfRules, "check(std.lower(name) == code, name: \"low\")")]
    public async Task While_the_migrations_have_a_function_of_the_name_it_says_std(
        string members,
        string written
    )
    {
        const string first =
            $"create module sales\ncreate {Lower}\ncreate entity Shop {{ id: Int @primary; code: String; name: String }}\n";

        var schema = Schema("", members, "lower");
        var second = Created([first], schema);

        await Assert.That(second).Contains(written);
        await Assert.That(Created([first, second], schema)).DoesNotContain("entity");
    }

    [Test]
    public async Task A_function_that_comes_later_leaves_the_check_as_it_is()
    {
        var first = Created([], Schema("", OfRules, "lower"));

        var schema = Schema(
            Lower,
            OfRules.Replace("rules {", "rules { index(lower(code));"),
            "std.lower"
        );

        var second = Created([first], schema);

        await Assert.That(second).Contains("create function lower");
        await Assert.That(second).DoesNotContain("check(");
        await Assert.That(Created([first, second], schema)).IsEmpty();
    }

    [Test]
    public async Task The_check_of_a_scalar_of_another_module_keeps_its_meaning()
    {
        const string Scalars =
            "module shared\nscalar Code extending String @check(length(code) == 3, name: \"three\")\n";

        const string Entities =
            "module sales\nfunction length(value: String): Int = \"length\"\n"
            + "entity Shop { id: Int @primary; code: shared.Code; name: String; rules { index(length(name)) } }\n";

        var first = Created([], Scalars, Entities);

        await Assert.That(first).Contains("check(std.length(code) == 3, name: \"three\")");
        await Assert.That(Created([first], Scalars, Entities)).IsEmpty();
    }

    [Test]
    public async Task Another_condition_is_another_check()
    {
        var first = Created([], Schema("", OfRules, "lower"));
        var schema = Schema("", OfRules, "upper");
        var second = Created([first], schema);

        await Assert.That(second).Contains("remove check(name: \"low\")");
        await Assert.That(second).Contains("add check(upper(name) == code, name: \"low\")");
        await Assert.That(Created([first, second], schema)).IsEmpty();
    }

    // A function of a text and a duration (126) in one condition, also beside functions of the module by their names.
    [Test]
    [Arguments("", "check(length(trim(code)) > 0 && until > starts + minutes(5), name: \"open\")")]
    [Arguments(
        "function length(value: String): Int = \"length\"\nfunction minutes(n: Int): Int = \"abs\"",
        "check(std.length(trim(code)) > 0 && until > starts + std.minutes(5), name: \"open\")"
    )]
    public async Task A_function_of_a_text_and_a_duration_are_replayed(
        string functions,
        string written
    )
    {
        var prefix = functions.Length == 0 ? string.Empty : "std.";

        var schema =
            $"module sales\n{functions}\nentity Shop {{ id: Int @primary; code: String; starts: DateTime; until: DateTime; rules {{ check({prefix}length(trim(code)) > 0 && until > starts + {prefix}minutes(5), name: \"open\") }} }}\n";

        var first = Created([], schema);

        await Assert.That(first).Contains(written);
        await Assert.That(Created([first], schema)).IsEmpty();
    }

    // ORM066 is of the check, and not of each entity of another file that uses its scalar.
    [Test]
    public async Task The_warning_of_a_scalar_that_other_files_use_is_told_once()
    {
        const string Entity = "{ id: Int @primary; mail: Mail }\n";

        var project = Project(
            "module sales\nscalar Mail extending String @check(lower(mail) == mail)\n",
            "module sales\nentity Shop " + Entity,
            "module sales\nentity Store " + Entity
        );

        await Assert
            .That(project.Diagnostics.Select(x => x.Descriptor.Id))
            .IsEquivalentTo(["ORM066"]);
        await Assert.That(project.HasErrors).IsFalse();
    }

    private static string Schema(string before, string members, string function) =>
        $"module sales\n{before}\nentity Shop {{ id: Int @primary; code: String; {members.Replace("{0}", function)} }}\n";
}
