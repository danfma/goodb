using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.Providers.ConformanceTests;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A rule of the schema reads no path but a part of a reference (#290): what is refused is said for what the first name
/// is (#246).
/// </summary>
public sealed class RefusedValuePathTests
{
    [Test]
    [Arguments(
        "at.year > 2000",
        "does not read the parts of a date or of a moment, such as 'at.year'"
    )]
    [Arguments(
        "wall.hour > 2",
        "does not read the parts of a date or of a moment, such as 'wall.hour'"
    )]
    [Arguments(
        "day.month == 1",
        "does not read the parts of a date or of a moment, such as 'day.month'"
    )]
    [Arguments(
        "at.date.year > 2000",
        "does not read the parts of a date or of a moment, such as 'at.date'"
    )]
    [Arguments("day.hour > 2", "'hour' is no member of the type Date")]
    [Arguments("clock.hour > 2", "GoodbQL reads no part of a Time")]
    [Arguments("name.Length > 2", "does not call 'length(name)', which 'name.Length' is now")]
    [Arguments("data.Length > 2", "does not call 'length(data)', which 'data.Length' is now")]
    [Arguments("name.size > 2", "'size' is no member of the type String")]
    [Arguments("doc.total > 2", "does not read inside a Json")]
    [Arguments("text.total > 2", "does not read inside a JsonText")]
    [Arguments("n.value > 2", "'value' is no member of the type Int")]
    [Arguments(
        "owner.name != \"\"",
        "relationship navigation is not allowed in a check expression; 'owner' alone"
    )]
    [Arguments("visits.count > 2", "relationship navigation is not allowed in a check expression")]
    [Arguments("tags.count > 2", "'tags' is a collection, which a check does not read")]
    public async Task A_check_says_what_it_does_not_read(string condition, string message)
    {
        var result = Run($"check({condition})");

        await Assert.That(result).Contains("ORM132 ");
        await Assert.That(result).Contains(message);
    }

    [Test]
    [Arguments("nothing.year > 2000")]
    [Arguments("nothing.a.b > 2000")]
    public async Task A_name_that_is_no_member_is_said_to_be_none(string condition)
    {
        var result = Run($"check({condition})");

        await Assert.That(result).Contains("ORM031 ");
        await Assert.That(result).Contains("nothing");
    }

    [Test]
    [Arguments(null, "check", true, true)]
    [Arguments("PostgreSql", "check", true, false)]
    [Arguments(null, "postgres::check", true, false)]
    [Arguments(null, "sqlite::check", false, true)]
    [Arguments("Sqlite", "check", false, true)]
    public async Task The_advice_names_the_SQL_of_each_database_that_holds_the_check(
        string? databases,
        string rule,
        bool postgres,
        bool sqlite
    )
    {
        var said = Run($"{rule}(at.year > 2000)", databases)
            .Split('\n')
            .Single(x => x.StartsWith("ORM132 ", System.StringComparison.Ordinal));

        var advice = said[said.IndexOf("write SQL", System.StringComparison.Ordinal)..];

        await Assert.That(advice.Contains("postgres::check")).IsEqualTo(postgres);
        await Assert.That(advice.Contains("sqlite::check")).IsEqualTo(sqlite);
        await Assert.That(advice.Contains("time zone")).IsEqualTo(postgres);
    }

    [Test]
    public async Task The_advised_checks_build()
    {
        var result = Run(
            "postgres::check(\"extract(year from at at time zone 'UTC') > 2000\", language: \"sql\", name: \"at_year\"); "
                + "sqlite::check(\"at > '2001'\", language: \"sql\", name: \"at_year\")"
        );

        await Assert.That(result).IsEmpty();
    }

    [Test]
    [Arguments(
        "index(n, where: at.year > 2000)",
        "an index does not read the parts of a date or of a moment"
    )]
    [Arguments("index(n, where: nothing.year > 2000)", "nothing")]
    [Arguments(
        "postgres::policy(at.year > 2000 && session.tz != \"\")",
        "a policy does not read the parts of a date or of a moment, such as 'at.year'; compare 'at' itself"
    )]
    public async Task An_index_and_a_policy_say_it_of_themselves(string rule, string message)
    {
        var result = Run(rule);

        await Assert.That(result).Contains(message);
        await Assert.That(result).DoesNotContain("::check(");
    }

    // The 'where' of a 'matched by' is read as the condition of an index, and no SQL is picked by it.
    [Test]
    [Arguments("e.visits.count > 0", "relationship navigation is not allowed")]
    [Arguments("e.tags.count > 0", "'tags' is a collection")]
    [Arguments("e.at.year > 2000", "an index does not read the parts of a date or of a moment")]
    public async Task The_condition_of_a_matched_by_says_what_it_does_not_read(
        string condition,
        string message
    )
    {
        var result = Run(
            "unique(n, where: n > 0)",
            unit: $"mutation m(id: Int) {{ insert Event e matched by e.n where {condition} {{ e.id = id }} else discard }}"
        );

        await Assert.That(result).Contains("ORM509 ");
        await Assert.That(result).Contains(message);
        await Assert.That(result).DoesNotContain("is not defined");
        await Assert.That(result).DoesNotContain("language:");
    }

    [Test]
    public async Task The_advised_condition_of_an_index_builds()
    {
        var result = Run(
            "postgres::index(n, where: \"extract(year from day) > 2000\", language: \"sql\", name: \"recent\")"
        );

        await Assert.That(result).IsEmpty();
    }

    // PostgreSQL compares no 'json', so there is no value of a JsonText to send the writer to (#278).
    [Test]
    public async Task A_policy_does_not_advise_comparing_a_JsonText()
    {
        var result = Run("postgres::policy(text.total > 2 && session.tz != \"\")");

        await Assert.That(result).Contains("a policy does not read inside a JsonText");
        await Assert.That(result).DoesNotContain("compare 'text'");
    }

    [Test]
    public async Task A_policy_still_advises_comparing_a_Json()
    {
        var result = Run("postgres::policy(doc.total > 2 && session.tz != \"\")");

        await Assert.That(result).Contains("compare 'doc' itself");
    }

    // The message names the rule that was written (#278).
    [Test]
    [Arguments("postgres::policy(text == \"{}\" && session.tz != \"\")", "policy")]
    [Arguments("check(text == \"{}\")", "check")]
    public async Task A_comparison_of_a_JsonText_names_the_rule(string rule, string name)
    {
        var result = Run(rule);

        await Assert
            .That(result)
            .Contains(
                $"ORM030 Constraint '{name}' cannot be applied to member 'text' of type 'JsonText'"
            );
    }

    private static string Run(string rule, string? databases = null, string unit = "")
    {
        var schema = $$"""
            module app
            entity Person { id: Int @primary }
            entity Visit { id: Int @primary; parent: Event }
            entity Event {
              id: Int @primary
              at: DateTime
              wall: LocalDateTime
              day: Date
              clock: Time
              name: String
              data: Bytes
              doc: Json
              text: JsonText
              n: Int
              owner: Person
              visits: Set<Visit>(owner: parent)
              tags: Set<String>(table: "tags")
              rules { {{rule}} }
            }
            {{unit}}
            """;

        var options = new Dictionary<string, string>();

        if (databases is not null)
        {
            options[TestOptionsProvider.Databases] = databases;
        }

        var result = GeneratorTestHarness
            .CreateUntrackedDriver(options, new TestAdditionalText("schema/app.goql", schema))
            .RunGenerators(CSharpCompilation.Create("RefusedValuePath"))
            .GetRunResult();

        return string.Join(
            '\n',
            result.Diagnostics.Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}")
        );
    }
}
