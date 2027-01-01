using System;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// What <c>create</c> writes of a call of the language (105) while the migrations still have a function of its name, which the
/// schema declares no more.
/// </summary>
public sealed class CreateFormerFunctionTests
{
    private const string Lower = "function lower(value: String): String = \"lower\"";

    private const string Now = "function now(): DateTime = \"clock_timestamp\"";

    private const string Name = "name: String";

    private const string At = "at: DateTime @default(now())";

    [Test]
    [Arguments(Lower, "lower", Name, "rules { index(lower(name)) }", "add index(std.lower(name))")]
    [Arguments(
        Lower,
        "lower",
        Name,
        "rules { unique(lower(name)) }",
        "add unique(std.lower(name))"
    )]
    [Arguments(
        Lower,
        "lower",
        Name,
        "rules { unique(lower(name), where: id > 0) }",
        "add unique(std.lower(name), where: id > 0)"
    )]
    [Arguments(Now, "now", At, "", "alter at: DateTime @default(std.now())")]
    public async Task What_becomes_a_call_of_the_language_is_written_once(
        string function,
        string name,
        string member,
        string rules,
        string written
    )
    {
        var first = Created([], Schema(function, member, rules));
        var without = Schema("", member, rules);
        var second = Created([first], without);

        await Assert.That(second).Contains(written);

        var third = Created([first, second], without);

        await Assert.That(third).DoesNotContain("entity");
        await Assert.That(third).Contains($"To remove it, write:\n// drop function {name}");

        var dropped = $"{third}\ndrop function {name}\n";

        await Assert.That(Created([first, second, dropped], without)).IsEmpty();
    }

    // It is there with nothing that calls it, which a migration written by hand may leave.
    [Test]
    public async Task What_is_new_is_written_as_a_call_of_the_language()
    {
        const string Unused =
            "create module sales\ncreate "
            + Lower
            + "\ncreate "
            + Now
            + "\ncreate entity Other { id: Int @primary }\n";

        const string Other = "entity Other { id: Int @primary }\n";

        var schema = Schema("", $"{Name}; {At}", "rules { index(lower(name)) }") + Other;
        var text = Created([Unused], schema);

        await Assert.That(text).Contains("index(std.lower(name))");
        await Assert.That(text).Contains("@default(std.now())");

        var dropped = text + "\ndrop function lower\ndrop function now\n";

        await Assert.That(Created([Unused, dropped], schema)).IsEmpty();
    }

    [Test]
    public async Task A_relation_that_becomes_a_value_has_its_default_of_the_language()
    {
        const string Day = "module sales\nentity Day { at: DateTime @primary }\n";

        var first = Created(
            [],
            $"{Day}{Now}\nentity Shop {{ id: Int @primary; {At}; day: Day by (at) }}\n"
        );

        var without =
            $"{Day}entity Shop {{ id: Int @primary; {At}; day_at: DateTime @default(now()) }}\n";

        var second = Created([first], without);

        await Assert.That(second).Contains("alter day_at: DateTime @default(std.now())");
        await Assert.That(second).DoesNotContain("@default(now())");
        await Assert.That(Created([first, second], without)).DoesNotContain("entity");
    }

    [Test]
    public async Task What_the_module_still_declares_is_called_as_before()
    {
        var first = Created([], Schema(Lower, Name, "rules { index(lower(name)) }"));
        var second = Created([first], Schema(Lower, Name, "rules { unique(lower(name)) }"));

        await Assert.That(second).Contains("add unique(lower(name))");
        await Assert.That(second).DoesNotContain("std.");
    }

    private static string Schema(string function, string member, string rules) =>
        $"module sales\n{function}\nentity Shop {{ id: Int @primary; {member}; {rules} }}\n";
}
