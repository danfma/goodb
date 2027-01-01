using System;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> and a replay make of <c>across_tenants: true</c> (118): nothing.</summary>
public sealed class CreateAcrossTenantsTests
{
    private const string Word = ", across_tenants: true";

    [Test]
    [Arguments("unique(code, number{0})")]
    [Arguments("unique(code, number, name: \"one\"{0})")]
    [Arguments("unique(code, where: number > 0{0})")]
    [Arguments("unique(note, distinct_nulls: false{0})")]
    [Arguments("unique(fold(code){0})")]
    [Arguments("postgres::no_overlap(starts, ends, per: number{0})")]
    public async Task Adding_it_or_taking_it_away_is_no_change(string rule)
    {
        var without = Schema(Of(rule, string.Empty));
        var with = Schema(Of(rule, Word));
        var first = Created([], without);

        await Assert.That(Created([], with)).IsEqualTo(first);
        await Assert.That(first).DoesNotContain("across_tenants");
        await Assert.That(Created([first], with)).IsEqualTo(string.Empty);
        await Assert.That(Created([first], without)).IsEqualTo(string.Empty);
    }

    // Without the word a rule over one member is written on that member.
    [Test]
    public async Task Over_one_member_it_is_what_the_member_says_alone()
    {
        var onMember = Schema("index(code, number)")
            .Replace("code: String", "code: String @unique", StringComparison.Ordinal);

        var inRules = Schema("index(code, number); unique(code, across_tenants: true)");
        var first = Created([], onMember);

        await Assert.That(Created([], inRules)).IsEqualTo(first);
        await Assert.That(Created([first], inRules)).IsEqualTo(string.Empty);
        await Assert.That(Created([first], onMember)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_rule_that_has_it_is_added_and_removed_as_one_without_it()
    {
        var bare = Schema("index(code, number)");
        var first = Created([], bare);

        foreach (
            var rule in new[] { "unique(code, note{0})", "unique(code, where: number > 0{0})" }
        )
        {
            var added = Created([first], Schema("index(code, number); " + Of(rule, Word)));

            await Assert
                .That(added)
                .IsEqualTo(
                    Created([first], Schema("index(code, number); " + Of(rule, string.Empty)))
                );

            await Assert.That(added).Contains("add unique(code");
            await Assert.That(Created([first, added], bare)).Contains("remove ");
        }
    }

    // A migration holds no rule against a policy, so there is nothing to silence in it.
    [Test]
    [Arguments("alter entity Shop { add unique(code, across_tenants: true) }")]
    [Arguments("alter entity Shop { adopt unique(code, across_tenants: true, name: \"one\") }")]
    [Arguments("alter entity Shop { add unique(code, where: id > 0, across_tenants: true) }")]
    [Arguments(
        "create entity Other { id: Int @primary; code: String; rules { unique(code, across_tenants: true) } }"
    )]
    [Arguments(
        "create entity Other { id: Int @primary; code: String @unique(across_tenants: true) }"
    )]
    [Arguments("alter entity Shop { add slug: String? @unique(across_tenants: true) }")]
    [Arguments("alter entity Shop { alter code: String @unique(across_tenants: true) }")]
    public async Task A_migration_that_has_it_is_refused(string statement)
    {
        var diagnostics = MigrationReplay
            .Run(
                [
                    MigrationParser.Parse(
                        "migrations/0001_m.goml",
                        "create module app; create entity Shop { id: Int @primary; code: String }"
                    ),
                    MigrationParser.Parse("migrations/0002_m.goml", "module app; " + statement),
                ],
                NamingConvention.SnakeCase,
                TargetDatabase.Every
            )
            .Diagnostics;

        var found = diagnostics.Single();

        await Assert.That(found.Descriptor.Id).IsEqualTo("ORM706");

        await Assert
            .That(found.Message)
            .Contains(
                "says nothing in a migration, which holds no rule against a policy; take it away"
            );
    }

    private static string Of(string rule, string word) =>
        rule.Replace("{0}", word, StringComparison.Ordinal);

    private static string Created(string[] migrations, string schema) =>
        CreatedFor(TargetDatabase.PostgreSql, migrations, schema);

    private static string Schema(string rules) =>
        $$"""
            module app
            postgres::extension btree_gist
            session tenant_id: Uuid
            function fold(value: String): String = "lower"
            entity Shop {
            id: Int @primary
            tenant_id: Uuid
            code: String
            note: String?
            number: Int
            starts: DateTime
            ends: DateTime
            rules { postgres::policy(tenant_id == session.tenant_id); check(starts < ends); {{rules}} }
            }
            """;
}
