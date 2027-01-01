using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 108: periods that do not overlap, of PostgreSQL.</summary>
public sealed class NoOverlapTests
{
    private const string Extension = "postgres::extension btree_gist\n";

    private const string Members =
        "id: Int @primary; room: Room; hall: Room?; seat: Seat; code: String; starts: DateTime; ends: DateTime; "
        + "until: DateTime?; since: DateTime?; day: Date; last: Date; at: LocalDateTime; to: LocalDateTime; time: Time; noon: Time; "
        + "tags: Set<String>(table: \"t_tags\"); numbers: List<Int>; doc: Json; cancelled: DateTime?;";

    private const string NoLength =
        "'postgres::no_overlap(starts, ends, …)' of 'T' needs a check that a period has a length: two of no length "
        + "never overlap, so both would be taken; write 'check(starts < ends)' in 'rules'";

    [Test]
    [Arguments(
        "postgres::no_overlap(starts, ends, per: room, where: cancelled is null)",
        "starts < ends",
        "CONSTRAINT \"t_room_id_starts_ends_excl\" EXCLUDE USING gist (\"room_id\" WITH =, tstzrange(\"starts\", \"ends\") WITH &&) WHERE (\"cancelled\" IS NULL)"
    )]
    [Arguments(
        "postgres::no_overlap(day, last)",
        "day < last",
        "CONSTRAINT \"t_day_last_excl\" EXCLUDE USING gist (daterange(\"day\", \"last\") WITH &&)"
    )]
    [Arguments(
        "postgres::no_overlap(at, to, per: (code, seat), name: \"one\")",
        "at < to",
        "CONSTRAINT \"one\" EXCLUDE USING gist (\"code\" WITH =, \"seat_hall\" WITH =, \"seat_number\" WITH =, tsrange(\"at\", \"to\") WITH &&)"
    )]
    [Arguments(
        "postgres::no_overlap(since, until, per: hall, where: code == \"a\" && since is not null)",
        "since < until",
        "(\"hall_id\" WITH =, tstzrange(\"since\", \"until\") WITH &&) WHERE ("
    )]
    [Arguments(
        "postgres::no_overlap(starts, ends, where: \"code <> ''\", language: \"sql\", name: \"x\")",
        "starts < ends",
        "(tstzrange(\"starts\", \"ends\") WITH &&) WHERE (code <> '')"
    )]
    public async Task The_table_is_made_with_it(string rule, string check, string sql)
    {
        var schema = Schema($"check({check}); {rule};");
        await Assert.That(Reported(schema)).IsEmpty();

        var generated = Generated(schema);
        await Assert.That(generated).Contains(sql);
        await Assert.That(generated).DoesNotMatch("ADD CONSTRAINT \"[^\"]+\" EXCLUDE");
        await Assert.That(generated).DoesNotContain("CREATE INDEX");
    }

    [Test]
    [Arguments("check(starts < ends)")]
    [Arguments("check(ends > starts, name: \"n\")")]
    [Arguments("postgres::check(starts < ends)")]
    [Arguments("check(starts < ends && id > 0)")]
    [Arguments("check(id > 0 && (code == \"a\" && ends > starts))")]
    public async Task A_check_that_a_period_has_a_length_counts(string check)
    {
        await Assert
            .That(Reported(Schema($"{check}; postgres::no_overlap(starts, ends, per: room);")))
            .IsEmpty();
    }

    [Test]
    [Arguments("")]
    [Arguments("check(starts <= ends);")]
    [Arguments("check(ends < starts);")]
    [Arguments("check(cancelled is not null || starts < ends);")]
    [Arguments("check(!(starts < ends));")]
    [Arguments("check(\"starts < ends\", language: \"sql\", name: \"n\");")]
    [Arguments("check(day < last);")]
    public async Task What_does_not_say_that_a_period_has_a_length_is_refused(string check)
    {
        var schema = Schema($"{check} postgres::no_overlap(starts, ends, per: room);");

        await Assert.That(Reported(schema)).IsEquivalentTo([$"ORM036 {NoLength}"]);
        await Assert.That(PlaceOf(schema)).IsEqualTo("no_overlap");
    }

    [Test]
    public async Task The_check_and_the_rule_may_each_come_from_what_the_entity_has()
    {
        const string both = """
            trait Held {
              starts: DateTime
              ends: DateTime
              rules { postgres::no_overlap(starts, ends) }
            }
            abstract entity Lasting {
              id: Int @primary
              starts: DateTime
              ends: DateTime
              rules { check(starts < ends) }
            }
            entity A extending Held { id: Int @primary; rules { check(starts < ends) } }
            entity B extending Lasting { rules { postgres::no_overlap(starts, ends) } }
            """;

        await Assert.That(Reported($"module app\n{both}")).IsEmpty();

        var without = both.Replace(
            "entity A extending Held { id: Int @primary; rules { check(starts < ends) } }",
            "entity A extending Held { id: Int @primary }"
        );

        await Assert
            .That(string.Join("|", Reported($"module app\n{without}")))
            .Contains("of 'A' needs a check that a period has a length");
    }

    [Test]
    [Arguments(
        "postgres::no_overlap(starts, last)",
        "ORM036",
        "'starts' is a DateTime and 'last' is a Date"
    )]
    [Arguments("postgres::no_overlap(time, noon)", "ORM036", "'time' is a Time")]
    [Arguments("postgres::no_overlap(code, ends)", "ORM036", "'code' is a String")]
    [Arguments("postgres::no_overlap(starts, starts)", "ORM036", "are one member")]
    [Arguments("postgres::no_overlap(room, ends)", "ORM036", "'room' is a reference")]
    [Arguments("postgres::no_overlap(starts, nothing)", "ORM031", "nothing")]
    [Arguments("postgres::no_overlap(since, until)", "ORM036", "where: since is not null")]
    [Arguments(
        "postgres::no_overlap(since, until, where: since is not null || id > 1)",
        "ORM036",
        "where: since is not null"
    )]
    [Arguments(
        "postgres::no_overlap(since, until, where: \"since is not null\", language: \"sql\", name: \"n\")",
        "ORM036",
        "where: since is not null"
    )]
    [Arguments("postgres::no_overlap(starts, ends, per: nothing)", "ORM031", "nothing")]
    [Arguments("postgres::no_overlap(starts, ends, per: doc)", "ORM508", "Json")]
    [Arguments("postgres::no_overlap(starts, ends, per: tags)", "ORM508", "collection")]
    [Arguments("postgres::no_overlap(starts, ends, per: numbers)", "ORM508", "collection")]
    [Arguments("postgres::no_overlap(starts, ends, per: (room, room))", "ORM508", "named twice")]
    [Arguments("postgres::no_overlap(starts, ends, per: starts)", "ORM508", "is the start")]
    [Arguments("postgres::no_overlap(starts, ends, per: (room, ends))", "ORM508", "is the end")]
    [Arguments("postgres::no_overlap(starts, ends, per: room.id)", "ORM508", "write 'room'")]
    [Arguments("postgres::no_overlap(starts)", "ORM109", "the start and the end")]
    [Arguments("postgres::no_overlap(starts, ends, room)", "ORM109", "the start and the end")]
    [Arguments("postgres::no_overlap(starts, ends, per: \"room\")", "ORM109", "'per:' takes")]
    [Arguments("postgres::no_overlap(starts, ends, nulls: same)", "ORM109", "'nulls:'")]
    [Arguments("postgres::no_overlap(starts, ends, using: \"gist\")", "ORM109", "'using:'")]
    [Arguments("no_overlap(starts, ends)", "ORM036", "write 'postgres::no_overlap(…)'")]
    [Arguments("sqlite::no_overlap(starts, ends)", "ORM036", "write 'postgres::no_overlap(…)'")]
    [Arguments(
        "postgres::no_overlap(starts, ends, where: \"a\", language: \"sql\")",
        "ORM502",
        "takes 'name:'"
    )]
    [Arguments(
        "postgres::no_overlap(starts, ends, name: \"n\"); unique(code, room, name: \"n\")",
        "ORM032",
        "'n'"
    )]
    [Arguments(
        "postgres::no_overlap(starts, ends, name: \"n\"); check(id > 0 && code == \"a\", name: \"n\")",
        "ORM032",
        "'n'"
    )]
    public async Task What_it_cannot_say_is_refused(string rule, string code, string said)
    {
        var reported = Reported(Schema($"check(starts < ends); check(since < until); {rule};"));

        await Assert.That(reported.Select(x => x[..6]).Distinct()).IsEquivalentTo([code]);
        await Assert.That(string.Join("\n", reported)).Contains(said);
    }

    [Test]
    [Arguments(null)]
    [Arguments("Sqlite")]
    [Arguments("PostgreSql;Sqlite")]
    public async Task A_project_that_runs_on_SQLite_too_is_refused(string? databases)
    {
        var schema = Schema(
            "check(starts < ends); postgres::no_overlap(starts, ends, per: room);",
            extension: databases == "Sqlite" ? "" : Extension
        );

        var reported = Reported(schema, databases);

        await Assert.That(reported).Count().IsEqualTo(1);
        await Assert.That(reported[0]).StartsWith("ORM036 ");
        await Assert.That(reported[0]).Contains("<GoodbDatabases>PostgreSql</GoodbDatabases>");
    }

    [Test]
    public async Task Members_to_be_alike_need_the_extension_and_a_period_alone_does_not()
    {
        const string rules = "check(starts < ends); postgres::no_overlap(starts, ends, per: room);";
        var reported = Reported(Schema(rules, extension: ""));

        await Assert.That(reported).Count().IsEqualTo(1);
        await Assert.That(reported[0]).StartsWith("ORM036 ");
        await Assert.That(reported[0]).Contains("'postgres::extension btree_gist'");

        await Assert
            .That(Reported(Schema(rules.Replace(", per: room", ""), extension: "")))
            .IsEmpty();
    }

    [Test]
    [Arguments("citext", "per: code", "a column of citext")]
    [Arguments("ext.citext", "per: code", "a column of ext.citext")]
    [Arguments("ext.citext", "per: (id, owner)", "a column of ext.citext")]
    [Arguments("varchar(20)", "per: (code, owner)", null)]
    public async Task A_column_type_without_equality_is_refused_in_a_key_of_a_reference_too(
        string type,
        string per,
        string? said
    )
    {
        var column = $"@postgres::column_type(\"{type}\")";

        var reported = Reported(
            $"module app\n{Extension}postgres::extension citext\n"
                + $"entity Owner {{ shop: Int; code: String {column}; rules {{ primary(shop, code) }} }}\n"
                + $"entity T {{ id: Int @primary; code: String {column}; owner: Owner; starts: DateTime; ends: DateTime\n"
                + $"rules {{ check(starts < ends); postgres::no_overlap(starts, ends, {per}) }} }}"
        );

        if (said is null)
        {
            await Assert.That(reported).IsEmpty();

            return;
        }

        await Assert.That(reported).Count().IsEqualTo(1);
        await Assert.That(reported[0]).StartsWith("ORM508 ");
        await Assert.That(reported[0]).Contains(said);
    }

    [Test]
    [Arguments("per: room", "over 'room' lacks 'tenant_id'")]
    [Arguments("where: id > 0", "over 'starts', 'ends' lacks 'tenant_id'")]
    [Arguments("per: (tenant_id, room)", null)]
    public async Task One_that_two_tenants_share_is_warned_of(string arguments, string? said)
    {
        var warned = Run(
            $"module app\n{Extension}session tenant_id: Uuid\n"
                + "entity T { id: Int @primary; tenant_id: Uuid; room: Int; starts: DateTime; ends: DateTime\n"
                + "rules { postgres::policy(tenant_id == session.tenant_id); check(starts < ends)\n"
                + $"postgres::no_overlap(starts, ends, {arguments}) }} }}",
            "PostgreSql"
        )
            .Diagnostics.Select(x =>
                $"{x.Id} {x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"
            )
            .ToList();

        if (said is null)
        {
            await Assert.That(warned).IsEmpty();

            return;
        }

        await Assert.That(warned).Count().IsEqualTo(1);
        await Assert.That(warned[0]).StartsWith("ORM361 'postgres::no_overlap' of 'T' ");
        await Assert.That(warned[0]).Contains(said);
    }

    [Test]
    public async Task It_is_no_annotation_of_a_member_and_no_rule_of_a_view()
    {
        var onMember = Reported(
            "module app\nentity T { id: Int @primary; a: DateTime @postgres::no_overlap(a, a) }"
        );

        await Assert.That(string.Join("\n", onMember)).StartsWith("ORM036 ");
        await Assert.That(string.Join("\n", onMember)).Contains("'rules' block");

        var ofView = Reported(
            "module app\nentity T { id: Int @primary; a: DateTime; b: DateTime }\n"
                + "@materialized view V { from t in T select { t.id, t.a, t.b } rules { primary(id); postgres::no_overlap(a, b) } }"
        );

        await Assert.That(string.Join("\n", ofView)).Contains("is no rule of a materialized view");
    }

    [Test]
    [Arguments("DateTime", "tstzrange")]
    [Arguments("LocalDateTime", "tsrange")]
    [Arguments("Date", "daterange")]
    public async Task A_scalar_over_a_type_of_a_period_is_of_one(string type, string range)
    {
        var schema =
            $"module app\nscalar Moment extending {type}\n"
            + "entity T { id: Int @primary; starts: Moment; ends: Moment?\n"
            + "rules { check(starts < ends); postgres::no_overlap(starts, ends) } }";

        await Assert.That(Reported(schema)).IsEmpty();

        await Assert
            .That(Generated(schema))
            .Contains($"EXCLUDE USING gist ({range}(\"starts\", \"ends\") WITH &&)");
    }

    [Test]
    public async Task An_external_entity_takes_none()
    {
        var reported = Reported(
            $"module app\n{Extension}external entity T {{ id: Int @primary; starts: DateTime; ends: DateTime\n"
                + "rules { check(starts < ends); postgres::no_overlap(starts, ends) } }"
        );

        await Assert
            .That(string.Join("\n", reported))
            .Contains("ORM551 'T' is external and takes no index and no 'postgres::no_overlap'");
    }

    [Test]
    public async Task No_conflict_names_it()
    {
        var conflict = Reported(
            Schema("check(starts < ends); postgres::no_overlap(starts, ends, per: room);")
                + "\nmutation add() { insert T t matched by t.room, t.starts, t.ends { t.id = 1 } else discard }"
        );

        await Assert.That(string.Join("\n", conflict)).Contains("is not a key of 'T'");
    }

    [Test]
    [Arguments(
        "day <= last",
        "per: room, includes_end: true",
        "CONSTRAINT \"t_room_id_day_last_excl\" EXCLUDE USING gist (\"room_id\" WITH =, daterange(\"day\", \"last\", '[]') WITH &&)"
    )]
    [Arguments(
        "day <= last",
        "includes_end: true, name: \"one\", per: (code, seat), where: cancelled is null",
        "CONSTRAINT \"one\" EXCLUDE USING gist (\"code\" WITH =, \"seat_hall\" WITH =, \"seat_number\" WITH =, "
            + "daterange(\"day\", \"last\", '[]') WITH &&) WHERE (\"cancelled\" IS NULL)"
    )]
    [Arguments(
        "day < last",
        "includes_end: false",
        "CONSTRAINT \"t_day_last_excl\" EXCLUDE USING gist (daterange(\"day\", \"last\") WITH &&)"
    )]
    public async Task The_last_day_belongs_to_the_period_where_the_rule_says_so(
        string check,
        string arguments,
        string sql
    )
    {
        var schema = Schema($"check({check}); postgres::no_overlap(day, last, {arguments});");

        await Assert.That(Reported(schema)).IsEmpty();
        await Assert.That(Generated(schema)).Contains(sql);
    }

    [Test]
    [Arguments("check(day <= last)")]
    [Arguments("check(last >= day, name: \"n\")")]
    [Arguments("check(id > 0 && (code == \"a\" && day <= last))")]
    [Arguments("check(day < last)")]
    [Arguments("check(last > day)")]
    public async Task A_period_of_one_day_is_one_where_its_last_day_belongs_to_it(string check)
    {
        await Assert
            .That(
                Reported(Schema($"{check}; postgres::no_overlap(day, last, includes_end: true);"))
            )
            .IsEmpty();
    }

    [Test]
    [Arguments("")]
    [Arguments("check(last <= day);")]
    [Arguments("check(day >= last);")]
    [Arguments("check(day == last);")]
    [Arguments("check(cancelled is not null || day <= last);")]
    [Arguments("check(\"day <= last\", language: \"sql\", name: \"n\");")]
    public async Task What_lets_a_period_end_before_it_begins_is_refused(string check)
    {
        var schema = Schema($"{check} postgres::no_overlap(day, last, includes_end: true);");

        await Assert
            .That(Reported(schema))
            .IsEquivalentTo([
                "ORM036 'postgres::no_overlap(day, last, …)' of 'T' needs a check that a period does not end before it "
                    + "begins: PostgreSQL refuses such a row without a word of which rule it breaks; write "
                    + "'check(day <= last)' in 'rules'",
            ]);

        await Assert.That(PlaceOf(schema)).IsEqualTo("no_overlap");
    }

    [Test]
    [Arguments("")]
    [Arguments(", includes_end: false")]
    public async Task A_period_without_its_last_day_still_needs_a_length(string option)
    {
        var schema = Schema($"check(day <= last); postgres::no_overlap(day, last{option});");

        await Assert
            .That(string.Join("\n", Reported(schema)))
            .Contains("has a length")
            .And.Contains("'check(day < last)'");
    }

    [Test]
    [Arguments("DateTime")]
    [Arguments("LocalDateTime")]
    public async Task A_moment_that_ends_a_period_never_belongs_to_it(string type)
    {
        foreach (var written in new[] { type, "Moment" })
        {
            var schema =
                $"module app\nscalar Moment extending {type}\n"
                + $"entity T {{ id: Int @primary; starts: {written}; ends: {written}\n"
                + "rules { check(starts < ends); postgres::no_overlap(starts, ends, includes_end: true) } }";

            var reported = Reported(schema);

            await Assert.That(reported).Count().IsEqualTo(1);
            await Assert.That(reported[0]).StartsWith("ORM036 'includes_end: true' ");

            await Assert
                .That(reported[0])
                .Contains("two bookings where one ends when the other begins would collide");

            await Assert
                .That(Reported(schema.Replace("includes_end: true", "includes_end: false")))
                .IsEmpty();
        }
    }

    [Test]
    public async Task A_scalar_over_a_day_may_be_the_last_one()
    {
        const string schema =
            "module app\nscalar Day extending Date\n"
            + "entity T { id: Int @primary; starts: Day; ends: Day?\n"
            + "rules { check(starts <= ends); postgres::no_overlap(starts, ends, includes_end: true) } }";

        await Assert.That(Reported(schema)).IsEmpty();

        await Assert
            .That(Generated(schema))
            .Contains("(daterange(\"starts\", \"ends\", '[]') WITH &&)");
    }

    [Test]
    [Arguments(
        "postgres::no_overlap(day, last, includes_end: \"true\")",
        "ORM109",
        "takes true or false"
    )]
    [Arguments(
        "postgres::no_overlap(day, last, includes_end: yes)",
        "ORM109",
        "takes true or false"
    )]
    [Arguments(
        "postgres::no_overlap(day, last, includes_end: true, includes_end: true)",
        "ORM109",
        "'includes_end:' is written twice"
    )]
    [Arguments("postgres::index(day, last, includes_end: true)", "ORM109", "'includes_end:'")]
    [Arguments("unique(day, last, includes_end: true)", "ORM109", "'includes_end:'")]
    [Arguments(
        "postgres::no_overlap(day, last, includes_end: true); postgres::no_overlap(day, last)",
        "ORM032",
        "'t_day_last_excl'"
    )]
    public async Task What_the_option_cannot_say_is_refused(string rule, string code, string said)
    {
        var reported = Reported(Schema($"check(day < last); {rule};"));

        await Assert.That(reported.Select(x => x[..6]).Distinct()).IsEquivalentTo([code]);
        await Assert.That(string.Join("\n", reported)).Contains(said);
    }

    [Test]
    public async Task A_project_of_SQLite_is_refused_with_the_option_too()
    {
        var reported = Reported(
            Schema("check(day <= last); postgres::no_overlap(day, last, includes_end: true);"),
            "PostgreSql;Sqlite"
        );

        await Assert.That(reported).Count().IsEqualTo(1);
        await Assert.That(reported[0]).StartsWith("ORM036 ");
        await Assert.That(reported[0]).Contains("<GoodbDatabases>PostgreSql</GoodbDatabases>");
    }

    private static string Schema(string rules, string extension = Extension) =>
        $"module app\n{extension}entity Room {{ id: Int @primary }}\n"
        + "entity Seat { hall: Int; number: Int; rules { primary(hall, number) } }\n"
        + $"entity T {{ {Members} rules {{ {rules} }} }}";

    private static string[] Reported(string schema, string? databases = "PostgreSql") =>
        [
            .. Run(schema, databases)
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error || x.Id == "CS8785")
                .Select(x =>
                    $"{x.Id} {x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"
                ),
        ];

    private static string PlaceOf(string schema)
    {
        var span = Run(schema, "PostgreSql").Diagnostics.Single().Location.SourceSpan;

        return schema.Substring(span.Start, span.Length);
    }

    private static string Generated(string schema) =>
        string.Join(
                '\n',
                Run(schema, "PostgreSql").GeneratedTrees.Select(x => x.GetText().ToString())
            )
            .Replace("\\\"", "\"")
            .Replace("\"\"", "\"");

    private static GeneratorDriverRunResult Run(string schema, string? databases) =>
        GeneratorTestHarness
            .CreateDriver(
                databases is null ? [] : new() { [TestOptionsProvider.Databases] = databases },
                new TestAdditionalText("schema/app.goql", schema)
            )
            .RunGenerators(CSharpCompilation.Create("NoOverlap"))
            .GetRunResult();
}
