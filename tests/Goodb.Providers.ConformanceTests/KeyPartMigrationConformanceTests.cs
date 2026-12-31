using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Migrations.Recording;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 040: the migrations over keys that name one part of a reference, <c>enrollment.id</c>, written by hand and by
/// <c>create</c>, on PostgreSQL and SQLite.
/// </summary>
public sealed class KeyPartMigrationConformanceTests
{
    private const string Enrollment =
        ""
        + "entity Enrollment { tenant_id: Int; id: Int; student_id: Int; rules { unique(tenant_id, id, student_id); primary(tenant_id, id) } } ";

    private const string Members =
        "id: Int @primary; tenant_id: Int; student_id: Int; sheet_date: Date; "
        + "enrollment: Enrollment by (tenant_id shared, id, student_id shared); ";

    private const string Key = "unique(tenant_id, enrollment.id, sheet_date)";

    private const string Sheet =
        Enrollment + "entity Sheet { " + Members + "rules { " + Key + "; } }";

    private const string Created =
        "create module school; "
        + "create "
        + Enrollment
        + "; create entity Sheet { "
        + Members
        + "}";

    private const string Uniques =
        "SELECT pg_get_constraintdef(oid) FROM pg_constraint "
        + "WHERE conrelid = 'school.sheet'::regclass AND contype = 'u' ORDER BY 1";

    private const string Exact = "UNIQUE (tenant_id, enrollment_id, sheet_date)";

    private const string Indexes =
        "SELECT regexp_replace(indexdef, '^CREATE (.*)INDEX (.*) ON .* USING btree ', '\\1\\2 ') FROM pg_indexes "
        + "WHERE schemaname = 'school' AND tablename = 'sheet' AND indexname <> 'sheet_pkey' ORDER BY 1";

    private const string SqliteIndexes =
        "SELECT sql FROM sqlite_master WHERE type = 'index' AND tbl_name = 'school.sheet' AND sql IS NOT NULL "
        + "ORDER BY name";

    // One entity with either of two keys, which an external table has both of, and what refers to it.
    private const string OneColumn = "Enrollment { code: Int @primary; tenant_id: Int } ";

    private const string TwoColumns =
        "Enrollment { code: Int; tenant_id: Int; rules { primary(tenant_id, code) } } ";

    private const string Referrer =
        "entity Sheet { id: Int @primary; seat: Int; enrollment: Enrollment } ";

    // The same with a reference that leaves, alone and beside one that stays, and what it leaves behind.
    private const string Leaver =
        "entity Sheet { id: Int @primary; seat: Int; former: Enrollment } ";

    private const string LeaverThatStays =
        "entity Sheet { id: Int @primary; seat: Int; enrollment: Enrollment; former: Enrollment } ";

    private const string LeaverThatShares =
        "entity Sheet { id: Int @primary; tenant_id: Int; former: Enrollment by (tenant_id shared, code) } ";

    private const string LeftSharing = "entity Sheet { id: Int @primary; tenant_id: Int } ";

    private const string Left = "entity Sheet { id: Int @primary; seat: Int } ";

    private const string Stayer = "entity Note { id: Int @primary; enrollment: Enrollment } ";

    private const string AtSheets = "@table(\"sheets\") ";

    private const string OfTwoColumns = "external entity " + TwoColumns + Referrer;

    private const string Note = "entity Note { id: Int @primary }";

    private const string IndexesOfAPart =
        "index(enrollment.id, sheet_date desc); unique(enrollment.id, where: student_id > 0)";

    private const string Keyed =
        "entity Enrollment { tenant_id: Int; id: Int; number: Int; rules { primary(tenant_id, id) } } ";

    private const string IndexedSheet =
        "entity Sheet { code: Int @primary; seat: Int; enrollment: Enrollment; "
        + "rules { index(enrollment.id, seat) } }";

    [Test]
    public async Task A_key_is_added_and_removed_under_the_names_of_parts()
    {
        await using var database = await AppliesAsync(
            Created,
            "alter entity Sheet { add " + Key + "; add unique(enrollment.id, student_id); }",
            "alter entity Sheet { remove unique(enrollment.id, student_id) }"
        );

        await Assert.That(await database.RowsAsync(Uniques)).IsEquivalentTo([Exact]);
    }

    [Test]
    public async Task A_renamed_reference_and_a_renamed_part_stay_in_the_key()
    {
        await using var database = await AppliesAsync(
            "create module school; create "
                + Enrollment
                + "; create entity Sheet { "
                + Members
                + "rules { "
                + Key
                + "; } }",
            "alter entity Sheet { rename enrollment to course }",
            "alter entity Enrollment { rename id to number }",
            "alter entity Sheet { remove unique(tenant_id, course.number, sheet_date); "
                + "add unique(tenant_id, course.number, sheet_date) }"
        );

        await Assert
            .That(await database.RowsAsync(Uniques))
            .IsEquivalentTo(["UNIQUE (tenant_id, course_number, sheet_date)"]);
    }

    [Test]
    [Arguments(Key)]
    [Arguments("unique(tenant_id, enrollment, sheet_date)")]
    public async Task What_create_removes_is_written_as_it_was_declared(string key)
    {
        var bare = Enrollment + "entity Sheet { " + Members + "}";
        var keyed = Authored(
            SchemaState.Empty,
            Enrollment + "entity Sheet { " + Members + "rules { " + key + "; } }"
        );
        var removed = Authored(Replayed(keyed), bare);

        await Assert.That(removed).Contains("remove " + key);
        await using var database = await AppliesAsync(keyed, removed);
        await Assert.That(await database.RowsAsync(Uniques)).IsEmpty();
    }

    [Test]
    [Arguments("enrollment", "enrollment.id", "UNIQUE (enrollment_id, sheet_date)")]
    [Arguments(
        "enrollment.id",
        "enrollment.tenant_id",
        "UNIQUE (enrollment_tenant_id, sheet_date)"
    )]
    [Arguments(
        "enrollment.id",
        "enrollment",
        "UNIQUE (enrollment_tenant_id, enrollment_id, sheet_date)"
    )]
    public async Task Create_sees_which_columns_of_a_reference_a_key_has(
        string before,
        string after,
        string catalogue
    )
    {
        const string Referred =
            "entity Enrollment { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } ";

        string Keyed(string named) =>
            Referred
            + "entity Sheet { id: Int @primary; enrollment: Enrollment; sheet_date: Date; "
            + $"rules {{ unique({named}, sheet_date) }} }}";

        var first = Authored(SchemaState.Empty, Keyed(before));
        var changed = Authored(Replayed(first), Keyed(after));

        await Assert.That(changed).Contains($"remove unique({before}, sheet_date)");
        await Assert.That(changed).Contains($"add unique({after}, sheet_date)");
        await using var database = await AppliesAsync(first, changed);
        await Assert.That(await database.RowsAsync(Uniques)).IsEquivalentTo([catalogue]);
    }

    // As with any other key, what refers to it is redeclared, whose columns change with it.
    [Test]
    [Arguments("enrollment.id, seat", "enrollment.tenant_id, seat")]
    [Arguments("enrollment, seat", "enrollment.id, seat")]
    [Arguments("enrollment.id, seat", "enrollment, seat")]
    [Arguments("enrollment.id, enrollment.tenant_id", "enrollment.tenant_id, enrollment.id")]
    [Arguments(
        "enrollment.id, seat, enrollment.tenant_id",
        "enrollment.id, enrollment.tenant_id, seat"
    )]
    public async Task Create_declares_again_a_primary_key_that_has_other_parts(
        string before,
        string after
    )
    {
        string Keyed(string named) =>
            "entity Enrollment { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
            + $"entity Grade {{ enrollment: Enrollment; seat: Int; rules {{ primary({named}) }} }} "
            + "entity Remark { id: Int @primary; grade: Grade }";

        var first = Authored(SchemaState.Empty, Keyed(before));
        var changed = Authored(Replayed(first), Keyed(after));

        var declared = changed[..changed.IndexOf("} run {", System.StringComparison.Ordinal)];
        await Assert.That(declared).StartsWith("module school");
        await Assert.That(declared).Contains($"add primary({after})");
    }

    [Test]
    public async Task A_kept_key_with_a_part_of_a_dropped_entity_can_be_planned()
    {
        var state = MigrationReplay
            .Run(
                [
                    MigrationParser.Parse(
                        "migrations/0001_m.goml",
                        Authored(SchemaState.Empty, Sheet)
                    ),
                    MigrationParser.Parse(
                        "migrations/0002_m.goml",
                        "module school; keep entity Sheet; keep entity Enrollment"
                    ),
                    MigrationParser.Parse(
                        "migrations/0003_m.goml",
                        "module school; drop entity Enrollment"
                    ),
                ],
                NamingConvention.SnakeCase
            )
            .Final;

        await Assert
            .That(() => Planned(state, "entity Other { id: Int @primary }"))
            .ThrowsNothing();
    }

    // What stays is a rule over all the columns that the reference has of its own, or it is another rule.
    [Test]
    [Arguments("@unique", "Enrollment", "UNIQUE (enrollment_tenant_id, enrollment_id)")]
    [Arguments("unique(enrollment.id);", "Enrollment", "")]
    [Arguments(
        "unique(enrollment.id);",
        "Enrollment by (tenant_id shared, id)",
        "UNIQUE (enrollment_id)"
    )]
    [Arguments("unique(enrollment.tenant_id);", "Enrollment by (tenant_id shared, id)", "")]
    [Arguments("@unique", "Enrollment by (tenant_id shared, id)", "")]
    public async Task A_reference_that_is_kept_keeps_no_other_unique_than_its_own(
        string unique,
        string type,
        string catalogue
    )
    {
        const string Referred =
            "entity Enrollment { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } ";

        const string Own = "entity Sheet { id: Int @primary; tenant_id: Int; ";

        var declaration =
            unique == "@unique"
                ? $"{Referred}{Own}enrollment: {type} @unique; }}"
                : $"{Referred}{Own}enrollment: {type}; rules {{ {unique} }} }}";

        var first = Authored(SchemaState.Empty, declaration);

        var kept = Authored(Replayed(first), Referred + Own + "}");

        await Assert.That(kept).Contains("keep enrollment");
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(first, kept)
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        string[] expected = catalogue.Length == 0 ? [] : [catalogue];
        await Assert.That(await database.RowsAsync(Uniques)).IsEquivalentTo(expected);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(first, kept);

        var uniques = await sqlite.RowsAsync(
            "SELECT 'UNIQUE (' || group_concat(c.name, ', ') || ')' "
                + "FROM pragma_index_list('school.sheet') AS i, pragma_index_info(i.name) AS c "
                + "WHERE i.origin = 'u' GROUP BY i.name"
        );

        await Assert.That(uniques).IsEquivalentTo(expected);
    }

    [Test]
    public async Task What_create_writes_gives_the_key_and_finds_nothing_more()
    {
        var first = Authored(SchemaState.Empty, Sheet);

        await Assert.That(first).Contains("enrollment.id");

        var added = Authored(
            Replayed(Authored(SchemaState.Empty, Enrollment + "entity Sheet { " + Members + "}")),
            Sheet
        );

        await Assert.That(added).Contains("add unique(tenant_id, enrollment.id, sheet_date)");
        await Assert.That(Authored(Replayed(first), Sheet)).IsEmpty();

        await using var database = await AppliesAsync(first);
        await Assert.That(await database.RowsAsync(Uniques)).IsEquivalentTo([Exact]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(first);
        await Assert.That(await sqlite.DifferenceAsync(first)).IsEmpty();
    }

    [Test]
    public async Task A_table_made_by_hand_with_the_exact_key_is_taken_by_a_baseline()
    {
        var first = Authored(SchemaState.Empty, Sheet);
        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA school; "
                + "CREATE TABLE school.enrollment (tenant_id integer, id integer, student_id integer NOT NULL, "
                + "CONSTRAINT enrollment_pkey PRIMARY KEY (tenant_id, id), "
                + "CONSTRAINT enrollment_tenant_id_id_student_id_key UNIQUE (tenant_id, id, student_id)); "
                + "CREATE TABLE school.sheet (id integer CONSTRAINT sheet_pkey PRIMARY KEY, "
                + "tenant_id integer NOT NULL, student_id integer NOT NULL, sheet_date date NOT NULL, "
                + "enrollment_id integer NOT NULL, "
                + "CONSTRAINT sheet_tenant_id_enrollment_id_sheet_date_key UNIQUE (tenant_id, enrollment_id, sheet_date), "
                + "CONSTRAINT sheet_tenant_id_enrollment_id_student_id_fkey "
                + "FOREIGN KEY (tenant_id, enrollment_id, student_id) "
                + "REFERENCES school.enrollment (tenant_id, id, student_id))"
        );

        var report = await new MigrationRecorder(
            Directory(("base", first)),
            database.DataSource,
            "1"
        ).BaselineAsync();

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Notes).IsEmpty();
        await Assert.That(Authored(Replayed(first), Sheet)).IsEmpty();
    }

    // An index over a part (096): added, followed through both renames, removed, and as one made at once.
    [Test]
    public async Task An_index_over_a_part_follows_the_renames_of_the_reference_and_of_the_part()
    {
        string[] texts =
        [
            Created,
            "alter entity Sheet { add index(enrollment.id, sheet_date desc); "
                + "add unique(enrollment.id, where: student_id > 0) }",
            "alter entity Sheet { rename enrollment to course }",
            "alter entity Enrollment { rename id to number }",
        ];

        await using var database = await AppliesAsync(texts);

        await Assert
            .That(await database.RowsAsync(Indexes))
            .IsEquivalentTo([
                "UNIQUE sheet_course_number_key (course_number) WHERE (student_id > 0)",
                "sheet_course_number_sheet_date_idx (course_number, sheet_date DESC)",
            ]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);
        await Assert.That(await sqlite.DifferenceAsync(texts)).IsEmpty();
        await Assert.That((await sqlite.RowsAsync(SqliteIndexes)).Count).IsEqualTo(2);

        string[] removed =
        [
            .. texts,
            "alter entity Sheet { remove index(name: \"sheet_course_number_sheet_date_idx\"); "
                + "remove index(name: \"sheet_course_number_key\") }",
        ];

        await using var without = await AppliesAsync(removed);
        await Assert.That(await without.RowsAsync(Indexes)).IsEmpty();
        await sqlite.AppliesAsync(removed);
        await Assert.That(await sqlite.RowsAsync(SqliteIndexes)).IsEmpty();
    }

    [Test]
    public async Task What_create_writes_of_an_index_over_a_part_gives_it_and_finds_nothing_more()
    {
        var bare = Enrollment + "entity Sheet { " + Members + "}";

        var indexed =
            Enrollment + "entity Sheet { " + Members + "rules { " + IndexesOfAPart + " } }";

        var first = Authored(SchemaState.Empty, bare);
        var added = Authored(Replayed(first), indexed);

        await Assert.That(added).Contains("add index(enrollment.id, sheet_date desc)");
        await Assert.That(Authored(Replayed(first, added), indexed)).IsEmpty();

        await using var database = await AppliesAsync(first, added);
        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(first, added);

        await Assert.That(await sqlite.DifferenceAsync(first, added)).IsEmpty();

        await Assert
            .That((await IndexDrift.StatusAsync(database, first, added)).Divergences)
            .IsEmpty();

        await Assert
            .That((await IndexDrift.StatusAsync(sqlite, first, added)).Divergences)
            .IsEmpty();
    }

    // Each change of the columns of a reference that an index has reaches the database.
    [Test]
    [Arguments("enrollment", "enrollment.id", "(enrollment_id, sheet_date)")]
    [Arguments("enrollment.id", "enrollment.tenant_id", "(enrollment_tenant_id, sheet_date)")]
    [Arguments(
        "enrollment.id, enrollment.tenant_id",
        "enrollment",
        "(enrollment_tenant_id, enrollment_id, sheet_date)"
    )]
    [Arguments(
        "enrollment.id desc, enrollment.tenant_id",
        "enrollment.id, enrollment.tenant_id desc",
        "(enrollment_id, enrollment_tenant_id DESC, sheet_date)"
    )]
    public async Task Create_sees_which_columns_of_a_reference_an_index_has(
        string before,
        string after,
        string catalogue
    )
    {
        string Indexed(string named) =>
            "entity Enrollment { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
            + "entity Sheet { id: Int @primary; enrollment: Enrollment; sheet_date: Date; "
            + $"rules {{ index({named}, sheet_date) }} }}";

        var first = Authored(SchemaState.Empty, Indexed(before));
        var changed = Authored(Replayed(first), Indexed(after));

        await using var database = await AppliesAsync(first, changed);
        await Assert.That((await database.RowsAsync(Indexes)).Single()).EndsWith(catalogue);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(first, changed);
        await Assert.That(await sqlite.DifferenceAsync(first, changed)).IsEmpty();
    }

    [Test]
    public async Task An_index_goes_with_the_reference_whose_part_it_names()
    {
        string[] texts =
        [
            Created,
            "alter entity Sheet { add index(enrollment.id, sheet_date) }",
            "alter entity Sheet { keep enrollment }",
        ];

        await using var database = await AppliesAsync(texts);
        await Assert.That(await database.RowsAsync(Indexes)).IsEmpty();

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);
        await Assert.That(await sqlite.RowsAsync(SqliteIndexes)).IsEmpty();
    }

    // The part leaves the key of the target: the index is removed by the name that the database has for it by then,
    // whatever was renamed in the same migration. The 'run' drops it under that name, which fails if it is another (096).
    [Test]
    [Arguments("", "enrollment", "seat")]
    [Arguments("alter entity Sheet { rename seat to place }; ", "enrollment", "place")]
    [Arguments("alter entity Sheet { rename enrollment to course }; ", "course", "seat")]
    public async Task An_index_is_removed_as_the_part_leaves_the_key_of_the_target(
        string rename,
        string reference,
        string member
    )
    {
        var index = $"sheet_{reference}_id_{member}_idx";

        var project =
            Keyed.Replace(", id)", ", number)")
            + $"entity Sheet {{ code: Int @primary; {member}: Int; {reference}: Enrollment }}";

        var run =
            $"postgres::sql {{ DROP INDEX school.{index}; "
            + $"ALTER TABLE school.sheet DROP CONSTRAINT sheet_{reference}_tenant_id_{reference}_id_fkey; "
            + "ALTER TABLE school.enrollment DROP CONSTRAINT enrollment_pkey; "
            + "ALTER TABLE school.enrollment ADD CONSTRAINT enrollment_pkey PRIMARY KEY (tenant_id, number); "
            + $"ALTER TABLE school.sheet RENAME COLUMN {reference}_id TO {reference}_number; "
            + ForeignKey(reference, "number")
            + " }; "
            + await MadeAgainOnSqliteAsync(index, project);

        string[] texts =
        [
            Authored(SchemaState.Empty, Keyed + IndexedSheet),
            "module school; "
                + rename
                + "declare { alter entity Enrollment { remove primary(tenant_id, id); add primary(tenant_id, number) }; "
                + $"alter entity Sheet {{ remove index(name: \"{index}\") }} }} run {{ {run} }}",
        ];

        await Assert.That(Authored(Replayed(texts), project)).IsEmpty();

        await using var database = await AppliesAsync(texts);
        await Assert.That(await database.RowsAsync(Indexes)).IsEmpty();

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);
        await Assert.That(await sqlite.RowsAsync(SqliteIndexes)).IsEmpty();
        await Assert.That(await sqlite.DifferenceAsync(texts)).IsEmpty();
    }

    // A kept table keeps the column and the index as they were, and both are given the name that the part has now (096).
    [Test]
    public async Task A_kept_entity_comes_back_with_its_index_after_the_part_was_renamed()
    {
        const string was = "sheet_enrollment_id_seat_idx";
        const string now = "sheet_enrollment_code_seat_idx";

        var project =
            Keyed.Replace(" id:", " code:").Replace(", id)", ", code)")
            + IndexedSheet.Replace("enrollment.id", "enrollment.code");

        string[] kept =
        [
            Authored(SchemaState.Empty, Keyed + IndexedSheet),
            "module school; keep entity Sheet",
            "module school; alter entity Enrollment { rename id to code }",
        ];

        var restored = Authored(Replayed(kept), project);
        await Assert.That(restored).DoesNotContain("index(");

        var run =
            "postgres::sql { ALTER TABLE school.sheet RENAME COLUMN enrollment_id TO enrollment_code; "
            + $"ALTER INDEX school.{was} RENAME TO {now}; "
            + ForeignKey("enrollment", "code")
            + " }; "
            + await MadeAgainOnSqliteAsync(was, project);

        string[] texts = [.. kept, restored.Replace("  todo", run)];
        await Assert.That(Authored(Replayed(texts), project)).IsEmpty();

        await using var database = await AppliesAsync(texts);

        await Assert
            .That(await database.RowsAsync(Indexes))
            .IsEquivalentTo([$"{now} (enrollment_code, seat)"]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);
        await Assert.That((await sqlite.RowsAsync(SqliteIndexes)).Single()).Contains(now);
        await Assert.That(await sqlite.DifferenceAsync(texts)).IsEmpty();
    }

    // A kept table keeps the key over a part as it was, whatever becomes of the part meanwhile (225).
    [Test]
    [Arguments(
        "unique(enrollment.id, seat)",
        "UNIQUE (enrollment_id, seat)",
        "sheet_enrollment_id_seat_key"
    )]
    [Arguments(
        "unique(enrollment.id, seat, name: \"one_seat\")",
        "UNIQUE (enrollment_id, seat)",
        "one_seat"
    )]
    [Arguments("unique(enrollment.id)", "UNIQUE (enrollment_id)", "sheet_enrollment_id_key")]
    [Arguments("primary(enrollment.id, seat)", "PRIMARY KEY (enrollment_id, seat)", "sheet_pkey")]
    public async Task A_kept_table_keeps_its_key_over_a_part_that_is_renamed_or_leaves(
        string key,
        string definition,
        string name
    )
    {
        const string rename = "alter entity Enrollment { rename id to code }";
        const string rekeyed =
            "declare { alter entity Enrollment { remove primary(tenant_id, id); add primary(tenant_id, number) } } run {}";

        var id = key.StartsWith("primary", System.StringComparison.Ordinal)
            ? ""
            : "code: Int @primary; ";

        var first = Authored(
            SchemaState.Empty,
            Keyed + $"entity Sheet {{ {id}seat: Int; enrollment: Enrollment; rules {{ {key} }} }}"
        );

        string[][] histories =
        [
            [first, "module school; keep entity Sheet", $"module school; {rename}"],
            [first, $"module school; keep entity Sheet; {rename}"],
            [first, "module school; keep entity Sheet", $"module school; {rekeyed}"],
            [
                first,
                $"module school; keep entity Sheet; {rename}",
                "module school; alter entity Enrollment { rename code to id }",
            ],
            // Another member takes the name that the part had.
            [
                first,
                "module school; keep entity Sheet",
                $"module school; {rename}; alter entity Enrollment {{ rename tenant_id to id }}",
            ],
        ];

        await Task.WhenAll(histories.Select(KeepsAsync));

        async Task KeepsAsync(string[] texts)
        {
            await using var database = await AppliedDatabase.CreateAsync();

            var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
                Directory(texts)
            );

            await Assert.That(report.Refusal?.Message).IsNull();

            await Assert
                .That(
                    await database.RowsAsync(
                        "SELECT conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint "
                            + $"WHERE conrelid = 'school.sheet'::regclass AND conname = '{name}'"
                    )
                )
                .IsEquivalentTo([$"{name} {definition}"]);

            await using var sqlite = SqliteAppliedDatabase.Create();
            await sqlite.AppliesAsync(texts);

            await Assert
                .That(await sqlite.TableSqlAsync("school.sheet"))
                .Contains(
                    definition.Replace("(", "(\"").Replace(", ", "\", \"").Replace(")", "\")")
                );
        }
    }

    // It comes back under the name that the part has now, and goes where the part left (225).
    [Test]
    [Arguments("unique(enrollment.id, seat)")]
    [Arguments("unique(enrollment.id, seat, name: \"one_seat\")")]
    public async Task A_kept_entity_comes_back_with_its_unique_after_the_part_was_renamed(
        string key
    )
    {
        var sheet =
            $"entity Sheet {{ code: Int @primary; seat: Int; enrollment: Enrollment; rules {{ {key} }} }}";

        var isNamed = key.Contains("name:", System.StringComparison.Ordinal);
        const string was = "sheet_enrollment_id_seat_key";
        const string now = "sheet_enrollment_code_seat_key";

        var project =
            Keyed.Replace(" id:", " code:").Replace(", id)", ", code)")
            + sheet.Replace("enrollment.id", "enrollment.code");

        string[] kept =
        [
            Authored(SchemaState.Empty, Keyed + sheet),
            "module school; keep entity Sheet",
            "module school; alter entity Enrollment { rename id to code }",
        ];

        var restored = Authored(Replayed(kept), project);
        await Assert.That(restored).DoesNotContain("unique(");

        var run =
            "postgres::sql { ALTER TABLE school.sheet RENAME COLUMN enrollment_id TO enrollment_code; "
            + (isNamed ? "" : $"ALTER TABLE school.sheet RENAME CONSTRAINT {was} TO {now}; ")
            + ForeignKey("enrollment", "code")
            + " }; sqlite::sql { DROP TABLE \"school.sheet\"; DROP TABLE \"school.enrollment\"; "
            + await TablesOnSqliteAsync(project)
            + "; }";

        string[] texts = [.. kept, restored.Replace("  todo", run)];
        await Assert.That(Authored(Replayed(texts), project)).IsEmpty();

        await using var database = await AppliesAsync(texts);

        await Assert
            .That(await database.RowsAsync(Uniques))
            .IsEquivalentTo(["UNIQUE (enrollment_code, seat)"]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);
        await Assert.That(await sqlite.DifferenceAsync(texts)).IsEmpty();
    }

    // The index of a kept table stays as it was too (225).
    [Test]
    public async Task A_kept_table_keeps_its_index_over_a_part_that_is_renamed()
    {
        string[] texts =
        [
            Authored(SchemaState.Empty, Keyed + IndexedSheet),
            "module school; keep entity Sheet",
            "module school; alter entity Enrollment { rename id to code }",
        ];

        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(texts)
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(await database.RowsAsync(Indexes))
            .IsEquivalentTo(["sheet_enrollment_id_seat_idx (enrollment_id, seat)"]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);

        await Assert
            .That((await sqlite.RowsAsync(SqliteIndexes)).Single())
            .Contains("sheet_enrollment_id_seat_idx");
    }

    // Two 'unique' that are told apart by their names, as the key loses a part (247).
    [Test]
    public async Task A_unique_with_a_twin_is_made_anew_as_the_key_of_the_target_loses_a_part()
    {
        const string sheet =
            "entity Sheet { code: Int @primary; seat: Int; enrollment: Enrollment; rules { RULES } }";

        var project =
            "entity Enrollment { tenant_id: Int; id: Int @primary; number: Int } "
            + sheet.Replace("RULES", "unique(enrollment.id, seat)");

        var first = Authored(
            SchemaState.Empty,
            Keyed
                + sheet.Replace(
                    "RULES",
                    "unique(enrollment.id, seat); unique(enrollment.tenant_id, seat)"
                )
        );

        var changed = Authored(Replayed(first), project);

        var run =
            "postgres::sql { ALTER TABLE school.sheet DROP CONSTRAINT sheet_enrollment_tenant_id_enrollment_id_fkey; "
            + "ALTER TABLE school.sheet DROP CONSTRAINT sheet_enrollment_tenant_id_seat_key; "
            + "ALTER TABLE school.sheet DROP COLUMN enrollment_tenant_id; "
            + "ALTER TABLE school.enrollment DROP CONSTRAINT enrollment_pkey; "
            + "ALTER TABLE school.enrollment ADD CONSTRAINT enrollment_pkey PRIMARY KEY (id); "
            + "ALTER TABLE school.sheet ADD CONSTRAINT sheet_enrollment_id_fkey "
            + "FOREIGN KEY (enrollment_id) REFERENCES school.enrollment (id); }; "
            + "sqlite::sql { DROP TABLE \"school.sheet\"; DROP TABLE \"school.enrollment\"; "
            + await TablesOnSqliteAsync(project)
            + "; }";

        string[] texts = [first, changed.Replace("  todo", run)];
        await Assert.That(Authored(Replayed(texts), project)).IsEmpty();

        await using var database = await AppliesAsync(texts);

        await Assert
            .That(await database.RowsAsync(Uniques))
            .IsEquivalentTo(["UNIQUE (enrollment_id, seat)"]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);
        await Assert.That(await sqlite.DifferenceAsync(texts)).IsEmpty();
    }

    // The index follows the key of the other reference, whose part its own shares: the person who changes the key removes
    // it, and Goodb adds the new one (248).
    [Test]
    public async Task An_index_over_a_shared_part_is_made_anew_as_the_key_of_the_other_reference_changes()
    {
        const string index = "sheet_site_id_enrollment_number_seat_idx";

        static string School(string site, string rule) =>
            $"entity Site {{ {site} }} "
            + "entity Enrollment { id: Int @primary; site: Site; number: Int; rules { unique(site, number) } } "
            + "entity Sheet { code: Int @primary; seat: Int; site: Site; enrollment: Enrollment by (site shared, number); "
            + rule
            + " }";

        const string rekeyed = "code: Int; zone: Int; rules { primary(code, zone) }";
        var project = School(rekeyed, "rules { index(enrollment, seat desc) }");

        var first = Authored(
            SchemaState.Empty,
            School("code: Int @primary; zone: Int", "rules { index(enrollment, seat) }")
        );

        var changed = Authored(Replayed(first), project);
        const string site = "REFERENCES school.site (code, zone)";

        var run =
            "postgres::sql { "
            + $"DROP INDEX school.{index}; "
            + "ALTER TABLE school.sheet DROP CONSTRAINT sheet_site_id_enrollment_number_fkey; "
            + "ALTER TABLE school.sheet DROP CONSTRAINT sheet_site_id_fkey; "
            + "ALTER TABLE school.enrollment DROP CONSTRAINT enrollment_site_id_fkey; "
            + "ALTER TABLE school.enrollment DROP CONSTRAINT enrollment_site_id_number_key; "
            + "ALTER TABLE school.site DROP CONSTRAINT site_pkey; "
            + "ALTER TABLE school.site ADD CONSTRAINT site_pkey PRIMARY KEY (code, zone); "
            + "ALTER TABLE school.enrollment RENAME COLUMN site_id TO site_code; "
            + "ALTER TABLE school.enrollment ADD COLUMN site_zone integer NOT NULL; "
            + $"ALTER TABLE school.enrollment ADD CONSTRAINT enrollment_site_code_site_zone_fkey FOREIGN KEY (site_code, site_zone) {site}; "
            + "ALTER TABLE school.enrollment ADD CONSTRAINT enrollment_site_code_site_zone_number_key UNIQUE (site_code, site_zone, number); "
            + "ALTER TABLE school.sheet RENAME COLUMN site_id TO site_code; "
            + "ALTER TABLE school.sheet ADD COLUMN site_zone integer NOT NULL; "
            + $"ALTER TABLE school.sheet ADD CONSTRAINT sheet_site_code_site_zone_fkey FOREIGN KEY (site_code, site_zone) {site}; "
            + "ALTER TABLE school.sheet ADD CONSTRAINT sheet_site_code_site_zone_enrollment_number_fkey "
            + "FOREIGN KEY (site_code, site_zone, enrollment_number) REFERENCES school.enrollment (site_code, site_zone, number); }; "
            + $"sqlite::sql {{ DROP TABLE \"school.sheet\"; DROP TABLE \"school.enrollment\"; DROP TABLE \"school.site\"; "
            + await TablesOnSqliteAsync(School(rekeyed, ""))
            + "; }";

        string[] texts = [first, changed.Replace("  todo", run)];
        await Assert.That(Authored(Replayed(texts), project)).IsEmpty();

        await using var database = await AppliesAsync(texts);

        await Assert
            .That(await database.RowsAsync(Indexes))
            .IsEquivalentTo([
                "sheet_site_code_site_zone_enrollment_number_seat_idx (site_code, site_zone, enrollment_number, seat DESC)",
            ]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);
        await Assert.That((await sqlite.RowsAsync(SqliteIndexes)).Count).IsEqualTo(1);
        await Assert.That(await sqlite.DifferenceAsync(texts)).IsEmpty();
    }

    // Goodb removes what follows the key of an external entity, before that key is another one (248).
    [Test]
    [Arguments("index(enrollment, seat)", "")]
    [Arguments("unique(enrollment, seat); unique(enrollment.code, seat, name: \"twin\")", "twin")]
    public async Task What_follows_the_key_of_an_external_entity_is_removed_before_it_changes(
        string rules,
        string left
    )
    {
        const string postgres =
            "CREATE SCHEMA school; CREATE TABLE school.enrollment (code integer PRIMARY KEY, tenant_id integer NOT NULL, "
            + "UNIQUE (tenant_id, code))";

        const string sqlite =
            "CREATE TABLE \"school.enrollment\" (\"code\" INTEGER PRIMARY KEY NOT NULL, \"tenant_id\" INTEGER NOT NULL, "
            + "UNIQUE (\"tenant_id\", \"code\"))";

        const string sheet = "entity Sheet { id: Int @primary; seat: Int; enrollment: Enrollment; ";

        var project =
            "external entity Enrollment { code: Int; tenant_id: Int; rules { primary(tenant_id, code) } } "
            + sheet
            + "}";

        var first = Authored(
            SchemaState.Empty,
            "external entity Enrollment { code: Int @primary; tenant_id: Int } "
                + sheet
                + $"rules {{ {rules} }} }}"
        );

        var changed = Authored(Replayed(first), project);

        await using var made = SqliteAppliedDatabase.Create();
        await made.ExecuteAsync(sqlite);
        await made.AppliesAsync(Authored(SchemaState.Empty, project));

        var run =
            $"postgres::sql {{ ALTER TABLE school.sheet DROP CONSTRAINT sheet_enrollment_id_fkey; "
            + (left.Length == 0 ? "" : $"ALTER TABLE school.sheet DROP CONSTRAINT {left}; ")
            + "ALTER TABLE school.sheet RENAME COLUMN enrollment_id TO enrollment_code; "
            + "ALTER TABLE school.sheet ADD COLUMN enrollment_tenant_id integer NOT NULL; "
            + "ALTER TABLE school.sheet ADD CONSTRAINT sheet_enrollment_tenant_id_enrollment_code_fkey "
            + "FOREIGN KEY (enrollment_tenant_id, enrollment_code) REFERENCES school.enrollment (tenant_id, code); }; "
            + $"sqlite::sql {{ DROP TABLE \"school.sheet\"; {await made.TableSqlAsync("school.sheet")}; }}";

        string[] texts = [first, changed.Replace("  todo", run)];
        await Assert.That(Authored(Replayed(texts), project)).IsEmpty();

        await using var database = await AppliedDatabase.CreateAsync();
        await database.ExecuteAsync(postgres);

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(texts)
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT indexname FROM pg_indexes WHERE schemaname = 'school' AND tablename = 'sheet'"
                )
            )
            .IsEquivalentTo(["sheet_pkey"]);

        await using var onSqlite = SqliteAppliedDatabase.Create();
        await onSqlite.ExecuteAsync(sqlite);
        await onSqlite.AppliesAsync(texts);

        await Assert
            .That(await onSqlite.TableSqlAsync("school.sheet"))
            .IsEqualTo(await made.TableSqlAsync("school.sheet"));
    }

    // The next statement that runs would make the foreign key anew over the columns of the new key, which only the SQL of
    // the 'declare' makes: whatever else the migration has goes before the external entity, or after that SQL (260).
    [Test]
    [Arguments(OneColumn + Referrer, "external entity " + TwoColumns + AtSheets + Referrer)]
    [Arguments(TwoColumns + AtSheets + Referrer, "external entity " + OneColumn + Referrer)]
    [Arguments(
        OneColumn
            + "entity Sheet { id: Int @primary; seat: Int; enrollment: Enrollment; rules { index(enrollment, seat) } }",
        "external entity " + TwoColumns + AtSheets + Referrer
    )]
    [Arguments(OneColumn + Referrer, OfTwoColumns, "module school @schema(\"moved\"); ")]
    [Arguments(OneColumn + Referrer, OfTwoColumns + Note)]
    [Arguments(
        OneColumn + Referrer,
        OfTwoColumns + "entity Note { id: Int @primary; enrollment: Enrollment }"
    )]
    [Arguments(
        OneColumn + Referrer,
        OfTwoColumns
            + "external entity Seal { id: Int @primary; enrollment: Enrollment } "
            + "entity Note { id: Int @primary; seal: Seal }"
    )]
    [Arguments(OneColumn + Referrer, OfTwoColumns + Note, "module school; ", Note)]
    [Arguments(
        OneColumn + Referrer,
        OfTwoColumns + "@table(\"notes\") " + Note,
        "module school; ",
        Note
    )]
    [Arguments(
        OneColumn + Referrer,
        "entity Enrollment { code: Int; tenant_id: Int; "
            + "rules { primary(tenant_id, code); index(code, tenant_id); postgres::policy(tenant_id == session::tenant) } } "
            + Referrer,
        "module school; session tenant: Int; "
    )]
    public async Task What_else_changes_does_not_make_the_key_to_an_external_entity_before_its_columns(
        string before,
        string after,
        string module = "module school; ",
        string keptMeanwhile = ""
    )
    {
        var first = "external entity " + before;
        List<string> texts = [Authored(SchemaState.Empty, first + keptMeanwhile)];

        if (keptMeanwhile.Length > 0)
        {
            texts.Add(Authored(Replayed([.. texts]), first));
        }

        var schema = module.Contains("moved", StringComparison.Ordinal) ? "moved" : "school";
        var isRenamed = after.Contains(AtSheets, StringComparison.Ordinal);
        var table = isRenamed ? "sheets" : "sheet";
        var tableOnSqlite = isRenamed ? table : $"{schema}.{table}";

        await using var made = SqliteAppliedDatabase.Create();
        await made.ExecuteAsync(ExternalTables("\"school.", "\"moved.", "\""));

        // What refers to a table that is adopted is as what refers to it while it is external.
        var external = after.StartsWith("external", StringComparison.Ordinal)
            ? after
            : OfTwoColumns;

        await made.AppliesAsync(Authored(SchemaState.Empty, external, module));
        var remade = await made.TableSqlAsync(tableOnSqlite);

        var (columns, key, target) = KeyAfter(after);

        texts.Add(
            Authored(Replayed([.. texts]), after, module)
                .Replace(
                    "  todo",
                    $"postgres::sql {{ {ColumnsMade($"{schema}.{table}", table, columns)} "
                        + $"ALTER TABLE {schema}.{table} ADD CONSTRAINT {table}_{columns}_fkey "
                        + $"{key} REFERENCES {schema}.enrollment {target}; }}; "
                        + $"sqlite::sql {{ DROP TABLE \"{tableOnSqlite}\"; {remade}; }}"
                )
        );

        await Assert.That(Authored(Replayed([.. texts]), after, module)).IsEmpty();

        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA school; CREATE SCHEMA moved; " + ExternalTables("school.", "moved.", "")
        );

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory([.. texts])
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT pg_get_constraintdef(oid) FROM pg_constraint "
                        + $"WHERE conrelid = '{schema}.{table}'::regclass AND contype = 'f'"
                )
            )
            .IsEquivalentTo([$"{key} REFERENCES {schema}.enrollment{target}"]);

        await using var onSqlite = SqliteAppliedDatabase.Create();
        await onSqlite.ExecuteAsync(ExternalTables("\"school.", "\"moved.", "\""));
        await onSqlite.AppliesAsync([.. texts]);

        await Assert.That(await onSqlite.TableSqlAsync(tableOnSqlite)).IsEqualTo(remade);
    }

    // Keeping reads the columns of a reference from the key of its target, so it stands before that key is another one
    // (273).
    [Test]
    // The two of the issue, and the way back.
    [Arguments(OneColumn + Leaver, TwoColumns + Left, "")]
    [Arguments(TwoColumns + Leaver, OneColumn + Left, "")]
    [Arguments(OneColumn + Leaver, TwoColumns, "")]
    [Arguments(TwoColumns + Leaver, OneColumn, "")]
    // A reference that stays, in the same entity and in another one.
    [Arguments(OneColumn + LeaverThatStays, TwoColumns + Referrer, "sheet")]
    [Arguments(TwoColumns + LeaverThatStays, OneColumn + Referrer, "sheet")]
    [Arguments(OneColumn + Leaver + Stayer, TwoColumns + Left + Stayer, "note")]
    [Arguments(TwoColumns + Leaver + Stayer, OneColumn + Left + Stayer, "note")]
    [Arguments(OneColumn + Leaver + Stayer, TwoColumns + Stayer, "note")]
    [Arguments(TwoColumns + Leaver + Stayer, OneColumn + Stayer, "note")]
    // The table takes another name, and what is over the reference goes with it.
    [Arguments(
        OneColumn
            + "entity Sheet { id: Int @primary; seat: Int; former: Enrollment; "
            + "rules { unique(former, seat); index(former.code, seat) } } ",
        TwoColumns + AtSheets + Left,
        ""
    )]
    // Another entity refers to the one that leaves, and stays or leaves too.
    [Arguments(
        OneColumn + Leaver + "entity Note { id: Int @primary; sheet: Sheet } ",
        TwoColumns + "entity Note { id: Int @primary } ",
        ""
    )]
    [Arguments(
        OneColumn + Leaver + "entity Note { id: Int @primary; sheet: Sheet } ",
        TwoColumns,
        ""
    )]
    // So does an external entity that leaves too, and the entity refers to itself.
    [Arguments(
        OneColumn
            + "entity Sheet { id: Int @primary; former: Enrollment; parent: Sheet? } "
            + "external entity Seal { id: Int @primary; sheet: Sheet } ",
        TwoColumns,
        ""
    )]
    // SQL may read the column, so the check and the index go before it.
    [Arguments(
        OneColumn
            + "entity Sheet { id: Int @primary; seat: Int; former: Enrollment; "
            + "rules { check(\"former_id > 0\", language: \"sql\", name: \"positive\"); "
            + "index(seat, where: \"former_id > 0\", language: \"sql\", name: \"former_seats\") } } ",
        TwoColumns + Left,
        ""
    )]
    // The new key has no more a part that the reference says.
    [Arguments(TwoColumns + LeaverThatShares, OneColumn + LeftSharing, "")]
    [Arguments(TwoColumns + LeaverThatShares, OneColumn, "")]
    // The columns have the same names, and another type.
    [Arguments(
        OneColumn + Leaver,
        "Enrollment { code: Long @primary; tenant_id: Int } " + Left,
        ""
    )]
    [Arguments(OneColumn + Leaver, "Enrollment { code: Long @primary; tenant_id: Int } ", "")]
    public async Task What_leaves_does_so_before_the_key_of_its_external_target_changes(
        string before,
        string after,
        string staying
    )
    {
        var first = Authored(SchemaState.Empty, "external entity " + before);
        var project = "external entity " + after;
        var written = Authored(Replayed(first), project);

        foreach (var verb in new[] { "keep", "drop" })
        {
            var second = written
                .Replace("keep ", verb + " ")
                .Replace(
                    "  todo",
                    staying.Length > 0 ? await StayingAsync(staying, after, verb) : "  todo"
                );

            string[] texts = [first, second];
            await Assert.That(Authored(Replayed(texts), project)).IsEmpty();

            // The owner of the table gave its key the other type already.
            var type = after.Contains("Long", StringComparison.Ordinal) ? "BIGINT" : "INTEGER";
            await using var database = await AppliedDatabase.CreateAsync();

            await database.ExecuteAsync(
                "CREATE SCHEMA school; CREATE SCHEMA moved; "
                    + ExternalTables("school.", "moved.", "")
                        .Replace("(code INTEGER", $"(code {type}")
            );

            var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
                Directory(texts),
                allowDestructive: true
            );

            await Assert.That(report.Refusal?.Message).IsNull();

            await using var sqlite = SqliteAppliedDatabase.Create();
            await sqlite.ExecuteAsync(ExternalTables("\"school.", "\"moved.", "\""));
            await sqlite.AppliesAsync(texts);

            var columns =
                before.StartsWith(OneColumn, StringComparison.Ordinal) ? new[] { "former_id" }
                : before.Contains("shared", StringComparison.Ordinal) ? ["former_code"]
                : ["former_code", "former_tenant_id"];

            var left = verb == "keep" ? columns : [];

            await Assert
                .That(
                    await database.RowsAsync(
                        "SELECT column_name FROM information_schema.columns "
                            + "WHERE table_schema = 'school' AND column_name LIKE 'former%' ORDER BY 1"
                    )
                )
                .IsEquivalentTo(left);

            await Assert
                .That(
                    await sqlite.RowsAsync(
                        "SELECT c.name FROM sqlite_master t, pragma_table_info(t.name) c "
                            + "WHERE t.type = 'table' AND c.name LIKE 'former%' ORDER BY 1"
                    )
                )
                .IsEquivalentTo(left);
        }
    }

    // The column that was kept is known by the type that it has, which 'restore' then widens (273).
    [Test]
    public async Task A_kept_entity_comes_back_with_the_type_that_the_key_of_its_target_took_as_it_left()
    {
        const string wider = "external entity Enrollment { code: Long @primary; tenant_id: Int } ";

        List<string> texts = [];

        foreach (
            var project in new[] { "external entity " + OneColumn + Leaver, wider, wider + Leaver }
        )
        {
            texts.Add(Authored(Replayed([.. texts]), project));
        }

        await using var database = await AppliedDatabase.CreateAsync();

        await database.ExecuteAsync(
            "CREATE SCHEMA school; CREATE TABLE school.enrollment (code bigint PRIMARY KEY, tenant_id integer NOT NULL)"
        );

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory([.. texts])
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT data_type FROM information_schema.columns WHERE column_name = 'former_id'"
                )
            )
            .IsEquivalentTo(["bigint"]);
    }

    // An entity of the project changes its key in the 'declare' itself, after the table has its new name (260).
    [Test]
    [Arguments(OneColumn + Referrer, TwoColumns + AtSheets + Referrer)]
    [Arguments(TwoColumns + AtSheets + Referrer, OneColumn + Referrer)]
    public async Task A_table_takes_another_name_as_the_key_of_its_target_in_the_project_changes(
        string before,
        string after
    )
    {
        var project = "entity " + after;
        var first = Authored(SchemaState.Empty, "entity " + before);

        var isRenamed = after.Contains(AtSheets, StringComparison.Ordinal);
        var table = isRenamed ? "sheets" : "sheet";
        var tableOnSqlite = isRenamed ? table : $"school.{table}";

        await using var made = SqliteAppliedDatabase.Create();
        await made.AppliesAsync(Authored(SchemaState.Empty, project));

        var (columns, key, target) = KeyAfter(after);

        var run =
            $"postgres::sql {{ {ColumnsMade($"school.{table}", table, columns)} "
            + $"ALTER TABLE school.enrollment DROP CONSTRAINT enrollment_pkey, ADD CONSTRAINT enrollment_pkey PRIMARY KEY {target}; "
            + $"ALTER TABLE school.{table} ADD CONSTRAINT {table}_{columns}_fkey {key} REFERENCES school.enrollment {target}; }}; "
            + $"sqlite::sql {{ DROP TABLE \"{tableOnSqlite}\"; DROP TABLE \"school.enrollment\"; "
            + $"{await made.TableSqlAsync("school.enrollment")}; {await made.TableSqlAsync(tableOnSqlite)}; }}";

        string[] texts = [first, Authored(Replayed(first), project).Replace("  todo", run)];
        await Assert.That(Authored(Replayed(texts), project)).IsEmpty();

        await using var database = await AppliesAsync(texts);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);
        await Assert.That(await sqlite.DifferenceAsync(texts)).IsEmpty();
    }

    // The columns stay and the name that the index had does not: the database still has the index, and has it once (096).
    [Test]
    [Arguments("index(enrollment.tenant_id, seat)", "index(tenant_id, seat)", "")]
    [Arguments(
        "index(enrollment.tenant_id, seat)",
        "index(tenant_id, seat)",
        "enrollment: Enrollment; "
    )]
    [Arguments(
        "index(enrollment.tenant_id, seat); index(tenant_id, seat)",
        "index(tenant_id, seat)",
        ""
    )]
    [Arguments(
        "index(tenant_id, seat); index(enrollment.tenant_id, seat)",
        "index(tenant_id, seat)",
        "enrollment: Enrollment; "
    )]
    public async Task An_index_over_a_shared_part_stays_as_one_over_the_member_that_holds_it(
        string before,
        string after,
        string reference
    )
    {
        const string referred =
            "entity Enrollment { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } } ";

        const string members = "entity Sheet { code: Int @primary; seat: Int; tenant_id: Int; ";

        var first = Authored(
            SchemaState.Empty,
            $"{referred}{members}enrollment: Enrollment by (tenant_id shared, id); rules {{ {before} }} }}"
        );

        var project = $"{referred}{members}{reference}rules {{ {after} }} }}";
        var second = Authored(Replayed(first), project);

        await Assert.That(Authored(Replayed(first, second), project)).IsEmpty();

        await using var database = await AppliesAsync(first, second);

        await Assert
            .That(await database.RowsAsync(Indexes))
            .IsEquivalentTo(["sheet_tenant_id_seat_idx (tenant_id, seat)"]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(first, second);
        await Assert.That((await sqlite.RowsAsync(SqliteIndexes)).Count).IsEqualTo(1);

        // The column of a reference that went is kept, which no new database has.
        if (reference.Length > 0)
        {
            await Assert.That(await sqlite.DifferenceAsync(first, second)).IsEmpty();
        }
    }

    // The file that makes the index takes its part away, and removes it by the name that the database gave it (096).
    [Test]
    public async Task An_index_of_the_same_file_is_removed_by_its_name()
    {
        const string index = "sheet_enrollment_id_seat_idx";

        var project =
            Keyed.Replace(", id)", ", number)")
            + "entity Sheet { code: Int @primary; seat: Int; enrollment: Enrollment }";

        var run =
            $"postgres::sql {{ DROP INDEX school.{index}; "
            + "ALTER TABLE school.sheet DROP CONSTRAINT sheet_enrollment_tenant_id_enrollment_id_fkey; "
            + "ALTER TABLE school.enrollment DROP CONSTRAINT enrollment_pkey; "
            + "ALTER TABLE school.enrollment ADD CONSTRAINT enrollment_pkey PRIMARY KEY (tenant_id, number); "
            + "ALTER TABLE school.sheet RENAME COLUMN enrollment_id TO enrollment_number; "
            + ForeignKey("enrollment", "number")
            + " }; "
            + await MadeAgainOnSqliteAsync(index, project);

        var text =
            $"create module school; create {Keyed}; create {IndexedSheet}; "
            + "declare { alter entity Enrollment { remove primary(tenant_id, id); add primary(tenant_id, number) }; "
            + $"alter entity Sheet {{ remove index(name: \"{index}\") }} }} run {{ {run} }}";

        await Assert.That(Authored(Replayed(text), project)).IsEmpty();

        await using var database = await AppliesAsync(text);
        await Assert.That(await database.RowsAsync(Indexes)).IsEmpty();

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(text);
        await Assert.That(await sqlite.RowsAsync(SqliteIndexes)).IsEmpty();
        await Assert.That(await sqlite.DifferenceAsync(text)).IsEmpty();
    }

    // The database renames a column under its index, which 'create' then has nothing to say of.
    [Test]
    public async Task An_index_over_a_part_follows_another_column_of_another_member()
    {
        var first = Authored(SchemaState.Empty, Keyed + IndexedSheet);
        var project = Keyed + IndexedSheet.Replace("seat: Int", "seat: Int @column(\"place\")");
        var second = Authored(Replayed(first), project);

        await Assert.That(second).DoesNotContain("index(");

        await using var database = await AppliesAsync(first, second);

        await Assert
            .That(await database.RowsAsync(Indexes))
            .IsEquivalentTo(["sheet_enrollment_id_place_idx (enrollment_id, place)"]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(first, second);
        await Assert.That(await sqlite.DifferenceAsync(first, second)).IsEmpty();
    }

    // One made by hand over exactly the column of the part is adopted, and one over the whole reference is not it.
    [Test]
    [Arguments("(enrollment_id, sheet_date)", null)]
    [Arguments("(tenant_id, enrollment_id, student_id, sheet_date)", "ORM575")]
    public async Task An_index_over_the_column_of_a_part_is_adopted(string columns, string? refusal)
    {
        const string adoption =
            "alter entity Sheet { adopt index(enrollment.id, sheet_date, name: \"by_hand\") }";

        await using var database = await AppliesAsync(Created);
        await database.ExecuteAsync($"CREATE INDEX by_hand ON school.sheet {columns}");

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            Directory(Created, adoption)
        );

        await Assert.That(report.Refusal?.Code).IsEqualTo(refusal);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(Created);
        await sqlite.ExecuteAsync($"CREATE INDEX by_hand ON \"school.sheet\" {columns}");
        var ofSqlite = await sqlite.ApplyAsync(Created, adoption);

        await Assert.That(ofSqlite.Refusal?.Code).IsEqualTo(refusal);
    }

    [Test]
    [Arguments("enrollment")]
    [Arguments("enrollment.id")]
    public async Task A_kept_index_over_a_dropped_entity_can_be_planned(string named)
    {
        var created = Authored(
            SchemaState.Empty,
            Enrollment + "entity Sheet { " + Members + $"rules {{ index({named}, sheet_date) }} }}"
        );

        var state = Replayed(
            created,
            "module school; keep entity Sheet; keep entity Enrollment",
            "module school; drop entity Enrollment"
        );

        await Assert
            .That(() =>
                Planned(state, "entity Sheet { id: Int @primary; tenant_id: Int; student_id: Int }")
            )
            .ThrowsNothing();
    }

    // The rule stays under the other name, in the order that each database takes the statements (096).
    [Test]
    [Arguments("tenant_id", "UNIQUE (tenant_id, seat)")]
    [Arguments("enrollment.tenant_id", "UNIQUE (enrollment_tenant_id, seat)")]
    public async Task A_unique_over_a_shared_part_is_made_again_once_the_reference_stops_sharing(
        string named,
        string catalogue
    )
    {
        const string single =
            "entity Enrollment { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } } ";

        const string members = "entity Sheet { code: Int @primary; seat: Int; tenant_id: Int; ";
        var referred = named == "tenant_id" ? single : Keyed;

        var first = Authored(
            SchemaState.Empty,
            $"{referred}{members}enrollment: Enrollment by (tenant_id shared, id); "
                + "rules { unique(enrollment.tenant_id, seat) } }"
        );

        var project =
            $"{referred}{members}enrollment: Enrollment; rules {{ unique({named}, seat) }} }}";

        var second = await WithTheReferenceMadeAgainAsync(
            Authored(Replayed(first), project),
            project
        );

        await Assert.That(Authored(Replayed(first, second), project)).IsEmpty();

        await using var database = await AppliesAsync(first, second);
        await Assert.That(await database.RowsAsync(Uniques)).IsEquivalentTo([catalogue]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(first, second);
        await Assert.That(await sqlite.DifferenceAsync(first, second)).IsEmpty();
    }

    // The part leaves while the table is kept: 'create' removes the index by the name that the table still has it under.
    [Test]
    public async Task A_kept_entity_comes_back_without_its_index_once_the_part_left()
    {
        const string index = "sheet_enrollment_id_seat_idx";
        var rekeyed = Keyed.Replace(", id)", ", number)");

        var project =
            rekeyed + "entity Sheet { code: Int @primary; seat: Int; enrollment: Enrollment }";

        string[] kept =
        [
            Authored(SchemaState.Empty, Keyed + IndexedSheet),
            "module school; keep entity Sheet",
            "module school; declare { alter entity Enrollment { remove primary(tenant_id, id); add primary(tenant_id, number) } } "
                + "run { postgres::sql { ALTER TABLE school.enrollment DROP CONSTRAINT enrollment_pkey; "
                + "ALTER TABLE school.enrollment ADD CONSTRAINT enrollment_pkey PRIMARY KEY (tenant_id, number); }; "
                + $"sqlite::sql {{ DROP TABLE \"school.enrollment\"; {await TablesOnSqliteAsync(rekeyed)}; }} }}",
        ];

        var restored = Authored(Replayed(kept), project);
        await Assert.That(restored).Contains($"remove index(name: \"{index}\")");

        var run =
            $"postgres::sql {{ DROP INDEX school.{index}; "
            + "ALTER TABLE school.sheet RENAME COLUMN enrollment_id TO enrollment_number; "
            + ForeignKey("enrollment", "number")
            + " }; "
            + await MadeAgainOnSqliteAsync(index, project);

        string[] texts = [.. kept, restored.Replace("  todo", run)];
        await Assert.That(Authored(Replayed(texts), project)).IsEmpty();

        await using var database = await AppliesAsync(texts);
        await Assert.That(await database.RowsAsync(Indexes)).IsEmpty();

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);
        await Assert.That(await sqlite.RowsAsync(SqliteIndexes)).IsEmpty();
        await Assert.That(await sqlite.DifferenceAsync(texts)).IsEmpty();
    }

    // An index that is gone at the end of its file is judged by nothing, and the file applies up to it (096).
    [Test]
    [Arguments("enrollment.id")]
    [Arguments("enrollment.missing")]
    public async Task An_index_that_includes_a_part_and_leaves_in_the_same_file_is_never_made(
        string part
    )
    {
        string[] texts =
        [
            Created,
            "alter entity Sheet { add postgres::index(sheet_date, include: ("
                + part
                + "), name: \"by_day\") }; "
                + "alter entity Sheet { remove index(name: \"by_day\") }",
        ];

        await using var database = await AppliesAsync(texts);
        await Assert.That(await database.RowsAsync(Indexes)).IsEmpty();
    }

    // The key of the target gets another member: the index is removed by the name that the database has for it, which its
    // columns no longer give once the reference has the new ones (096).
    [Test]
    public async Task An_index_over_a_part_is_made_anew_as_the_key_of_the_target_changes()
    {
        const string index = "sheet_enrollment_id_seat_idx";

        const string sheet =
            "entity Sheet { code: Int @primary; seat: Int; enrollment: Enrollment; "
            + "rules { index(enrollment.code, seat) } }";

        const string project =
            "entity Enrollment { code: Int; tenant_id: Int; rules { primary(tenant_id, code) } } "
            + sheet;

        var first = Authored(
            SchemaState.Empty,
            "entity Enrollment { code: Int @primary; tenant_id: Int } " + sheet
        );

        var changed = Authored(Replayed(first), project);

        var run =
            $"postgres::sql {{ DROP INDEX school.{index}; "
            + "ALTER TABLE school.sheet DROP CONSTRAINT sheet_enrollment_id_fkey; "
            + "ALTER TABLE school.enrollment DROP CONSTRAINT enrollment_pkey; "
            + "ALTER TABLE school.enrollment ADD CONSTRAINT enrollment_pkey PRIMARY KEY (tenant_id, code); "
            + "ALTER TABLE school.sheet ADD COLUMN enrollment_tenant_id integer NOT NULL; "
            + "ALTER TABLE school.sheet RENAME COLUMN enrollment_id TO enrollment_code; "
            + ForeignKey("enrollment", "code")
            + " CREATE INDEX sheet_enrollment_code_seat_idx ON school.sheet (enrollment_code, seat); }; "
            + await MadeAgainOnSqliteAsync(index, project);

        string[] texts = [first, changed.Replace("  todo", run)];
        await Assert.That(Authored(Replayed(texts), project)).IsEmpty();

        await using var database = await AppliesAsync(texts);

        await Assert
            .That(await database.RowsAsync(Indexes))
            .IsEquivalentTo(["sheet_enrollment_code_seat_idx (enrollment_code, seat)"]);

        await using var sqlite = SqliteAppliedDatabase.Create();
        await sqlite.AppliesAsync(texts);
        await Assert.That((await sqlite.RowsAsync(SqliteIndexes)).Count).IsEqualTo(1);
        await Assert.That(await sqlite.DifferenceAsync(texts)).IsEmpty();
    }

    // Another column of the reference is of a 'declare', whose SQL a person writes; without one there is nothing to write.
    private static async Task<string> WithTheReferenceMadeAgainAsync(
        string migration,
        string project
    ) =>
        migration.Replace(
            "  todo",
            "postgres::sql { ALTER TABLE school.sheet DROP CONSTRAINT sheet_tenant_id_seat_key; "
                + "ALTER TABLE school.sheet DROP CONSTRAINT sheet_tenant_id_enrollment_id_fkey; "
                + "ALTER TABLE school.sheet ADD COLUMN enrollment_tenant_id integer NOT NULL; "
                + "ALTER TABLE school.sheet ADD CONSTRAINT sheet_enrollment_tenant_id_seat_key UNIQUE (enrollment_tenant_id, seat); "
                + ForeignKey("enrollment", "id")
                + " }; sqlite::sql { DROP TABLE \"school.sheet\"; DROP TABLE \"school.enrollment\"; "
                + await TablesOnSqliteAsync(project)
                + "; }"
        );

    private static string ForeignKey(string reference, string part) =>
        $"ALTER TABLE school.sheet ADD CONSTRAINT sheet_{reference}_tenant_id_{reference}_{part}_fkey "
        + $"FOREIGN KEY ({reference}_tenant_id, {reference}_{part}) REFERENCES school.enrollment (tenant_id, {part});";

    // SQLite changes no key of a table: the index is dropped by its name, and both tables are made as the project has them.
    private static async Task<string> MadeAgainOnSqliteAsync(string index, string project) =>
        $"sqlite::sql {{ DROP INDEX \"school.{index}\"; DROP TABLE \"school.sheet\"; "
        + $"DROP TABLE \"school.enrollment\"; {await TablesOnSqliteAsync(project)}; }}";

    // The SQL that makes the tables of a project, and their indexes.
    private static async Task<string> TablesOnSqliteAsync(string project)
    {
        await using var made = SqliteAppliedDatabase.Create();
        await made.AppliesAsync(Authored(SchemaState.Empty, project));

        return string.Join(
            "; ",
            await made.RowsAsync(
                "SELECT sql FROM sqlite_master WHERE tbl_name LIKE 'school.%' AND sql IS NOT NULL ORDER BY rowid"
            )
        );
    }

    // The tables of another owner, in both schemas, with a key for either reference.
    private static string ExternalTables(string school, string moved, string quote) =>
        string.Concat(
            new[] { school, moved }.Select(x =>
                $"CREATE TABLE {x}enrollment{quote} (code INTEGER PRIMARY KEY NOT NULL, tenant_id INTEGER NOT NULL, UNIQUE (tenant_id, code)); "
            )
        )
        + $"CREATE TABLE {school}seal{quote} (id INTEGER PRIMARY KEY NOT NULL, enrollment_tenant_id INTEGER NOT NULL, enrollment_code INTEGER NOT NULL);";

    // The foreign key that a sheet has in that project: its columns as they name it, and what the catalog says of it.
    private static (string Columns, string Key, string Target) KeyAfter(string project) =>
        project.Contains("primary(tenant_id", StringComparison.Ordinal)
            ? (
                "enrollment_tenant_id_enrollment_code",
                "FOREIGN KEY (enrollment_tenant_id, enrollment_code)",
                "(tenant_id, code)"
            )
            : ("enrollment_id", "FOREIGN KEY (enrollment_id)", "(code)");

    // The SQL that gives the reference that stays its new columns; SQLite makes its table anew, with what was kept in it.
    private static async Task<string> StayingAsync(string table, string project, string verb)
    {
        var (columns, key, target) = KeyAfter(project);
        var isOfOneColumn = columns == "enrollment_id";

        // The columns that were kept are those of the key before.
        var kept = isOfOneColumn ? "former_tenant_id: Int; former_code: Int" : "former_id: Int";

        var held =
            table == "sheet" && verb == "keep"
                ? project.Replace("enrollment: Enrollment }", $"enrollment: Enrollment; {kept} }}")
                : project;

        await using var made = SqliteAppliedDatabase.Create();
        await made.ExecuteAsync(ExternalTables("\"school.", "\"moved.", "\""));
        await made.AppliesAsync(Authored(SchemaState.Empty, "external entity " + held));

        return $"postgres::sql {{ {ColumnsMade($"school.{table}", table, columns)} "
            + $"ALTER TABLE school.{table} ADD CONSTRAINT {table}_{columns}_fkey {key} REFERENCES school.enrollment {target}; }}; "
            + $"sqlite::sql {{ DROP TABLE \"school.{table}\"; {await made.TableSqlAsync($"school.{table}")}; }}";
    }

    // Takes the foreign key of a sheet away, and gives it the columns of the other one.
    private static string ColumnsMade(string table, string name, string columns) =>
        columns == "enrollment_id"
            ? $"ALTER TABLE {table} DROP CONSTRAINT {name}_enrollment_tenant_id_enrollment_code_fkey; "
                + $"ALTER TABLE {table} DROP COLUMN enrollment_tenant_id; "
                + $"ALTER TABLE {table} RENAME COLUMN enrollment_code TO enrollment_id;"
            : $"ALTER TABLE {table} DROP CONSTRAINT {name}_enrollment_id_fkey; "
                + $"ALTER TABLE {table} RENAME COLUMN enrollment_id TO enrollment_code; "
                + $"ALTER TABLE {table} ADD COLUMN enrollment_tenant_id integer NOT NULL;";

    private static SchemaState Replayed(params string[] texts) =>
        MigrationReplay
            .Run(
                [
                    .. texts.Select(
                        (x, i) => MigrationParser.Parse($"migrations/{i + 1:0000}_m.goml", x)
                    ),
                ],
                NamingConvention.SnakeCase
            )
            .Final;

    private static MigrationPlan Planned(
        SchemaState state,
        string project,
        string module = "module school; "
    )
    {
        var declared = DeclaredSchema.Read(
            [new SchemaSource("schema/school.goql", module + project, "snake_case")],
            NamingConvention.SnakeCase
        );

        return MigrationPlanner.Plan(
            state,
            SchemaShape.Of(declared.Modules, NamingConvention.SnakeCase),
            NamingConvention.SnakeCase,
            declared.Extensions
        );
    }

    private static string Authored(
        SchemaState state,
        string project,
        string module = "module school; "
    ) => Planned(state, project, module).Text;

    // Applies each file to an empty database, and holds what it then has to the schema.
    private static async Task<AppliedDatabase> AppliesAsync(params string[] texts)
    {
        var directory = Directory(texts);
        var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            directory,
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        var final = directory.InFileOrder.Replay.Final;
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, database.ConnectionString))
            .IsEqualTo(string.Empty);

        return database;
    }
}
