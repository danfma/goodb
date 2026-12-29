using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A record as a parameter, and an insert from a list of them (055).</summary>
public sealed class ListInsertTests
{
    private const string Schema = """
        module app;
        entity Venue { tenant_id: Uuid; id: Uuid; name: String; rules { primary(tenant_id, id); } }
        entity Shift {
          tenant_id: Uuid;
          id: Uuid;
          venue: Venue? by (tenant_id shared, id);
          name: String;
          starts_at: Time;
          ends_at: Time?;
          note: String?;
          seen: DateTime?;
          wall: LocalDateTime?;

          rules {
            primary(tenant_id, id);
          }
        }
        entity Step {
          id: Long @primary @generated;
          label: String @unique;
          at: DateTime @default(std::now());
          version: Int @concurrency;
        }
        record NewShift {
          id: Uuid;
          name: String;
          starts_at: Time;
          ends_at: Time?;
          venue: Venue?;
          note: String?;
          seen: DateTime?;
          wall: LocalDateTime?;
        }
        record NewStep { label: String; at: DateTime; }
        """;

    private const string Units = """
        mutation add_shifts(tenant_id: Uuid, venue: Venue, shifts: List<NewShift>) {
          insert Shift s from row in shifts {
            s.tenant_id = tenant_id
            s.id = row.id
            s.venue = venue
            s.name = row.name
            s.starts_at = row.starts_at
            s.ends_at = row.ends_at
            s.seen = row.seen
            s.wall = row.wall
          }
        }
        mutation add_shifts_at(tenant_id: Uuid, shifts: List<NewShift>, venue: Venue) {
          insert Shift s from row in shifts matched by s.tenant_id, s.id {
            s.tenant_id = tenant_id
            s.id = row.id
            s.venue = venue
            s.name = row.name
            s.starts_at = row.starts_at
          }
          else update { s.name = row.name, s.starts_at = row.starts_at }
          returning s
        }
        mutation add_shift(tenant_id: Uuid, venue: Venue, shift: NewShift) {
          insert Shift s {
            s.tenant_id = tenant_id
            s.id = shift.id
            s.venue = venue
            s.name = shift.name
            s.starts_at = shift.starts_at
            s.ends_at = shift.ends_at
            s.seen = shift.seen
            s.wall = shift.wall
          }
        }
        mutation add_steps(steps: List<NewStep>) {
          insert Step s from row in steps { s.label = row.label }
          returning s.id
        }
        mutation add_steps_at(steps: List<NewStep>) {
          with first = (insert Step p { p.label = "first" })
          insert Step s from row in steps matched by s.label { s.label = row.label s.at = row.at }
          else discard
        }
        mutation add_and_return(name: String, steps: List<NewStep>) {
          with first = (insert Step p { p.label = name })
          insert Step s from row in steps { s.label = row.label }
          returning s
        }
        """;

    [Test]
    public async Task The_statements_compile()
    {
        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();
    }

    // Returning from a list insert gives ValueTask<IReadOnlyList<T>>, never an async iterator (055).
    [Test]
    public async Task Returning_from_a_list_gives_a_value_task_of_a_read_only_list()
    {
        var generated = Filled.Generated(Schema, Units);

        await Assert
            .That(generated)
            .Contains(
                "public async global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<Shift>> AddShiftsAt("
            );

        await Assert
            .That(generated)
            .Contains(
                "public async global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<long>> AddSteps("
            );

        await Assert
            .That(generated)
            .Contains(
                "public async global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<Step>> AddAndReturn("
            );

        await Assert.That(generated).DoesNotContain("IAsyncEnumerable");
        await Assert.That(generated).DoesNotContain("EnumeratorCancellation");
        await Assert.That(generated).DoesNotContain("yield ");
    }

    // Returning from a list insert gives ValueTask<IReadOnlyList<T>> also inside atomic, after a batch, and dropped.
    [Test]
    public async Task Returning_from_a_list_in_atomic_or_after_a_batch_reads_all_rows_before_returning()
    {
        const string JointUnits = """
            mutation add_atomic(steps: List<NewStep>) {
              atomic {
                insert Step s from row in steps { s.label = row.label }
                returning s.id
              }
            }
            mutation add_after_batch(first: String, second: String, steps: List<NewStep>) {
              with a = (insert Step p { p.label = first })
              insert Step q { q.label = second }
              insert Step s from row in steps { s.label = row.label }
              returning s
            }
            mutation add_dropped_before(steps: List<NewStep>, last: String) {
              insert Step s from row in steps { s.label = row.label }
              returning s.id
              insert Step p { p.label = last }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, JointUnits)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, JointUnits)).IsEmpty();

        var generated = Filled.Generated(Schema, JointUnits);

        await Assert
            .That(generated)
            .Contains(
                "public async global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<long>> AddAtomic("
            );

        await Assert
            .That(generated)
            .Contains(
                "public async global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<Step>> AddAfterBatch("
            );

        await Assert.That(generated).Contains("ExecuteBatchAsync(");
        await Assert.That(generated).Contains("Array.Empty<long>()");
        await Assert.That(generated).Contains("Array.Empty<Step>()");
        await Assert.That(generated).DoesNotContain("IAsyncEnumerable");
        await Assert.That(generated).DoesNotContain("EnumeratorCancellation");
        await Assert.That(generated).DoesNotContain("yield ");
    }

    [Test]
    public async Task A_null_item_names_the_list_parameter_and_its_position()
    {
        var generated = Filled.Generated(Schema, Units);

        await Assert.That(generated).DoesNotContain("ThrowIfNull(__item)");

        await Assert
            .That(generated)
            .Contains(
                "throw new global::System.ArgumentNullException(nameof(shifts), $\"Goodb: item at index {__at} is null.\");"
            );
    }

    // A member of the item is read as the row that was proposed, whatever its type.
    [Test]
    [Arguments("String")]
    [Arguments("Char")]
    [Arguments("Byte")]
    [Arguments("Short")]
    [Arguments("Int")]
    [Arguments("Long")]
    [Arguments("Float")]
    [Arguments("Double")]
    [Arguments("Decimal")]
    [Arguments("Decimal?")]
    [Arguments("Money")]
    [Arguments("Bool")]
    [Arguments("Uuid")]
    [Arguments("DateTime")]
    [Arguments("LocalDateTime")]
    [Arguments("Date")]
    [Arguments("Time")]
    [Arguments("Bytes")]
    [Arguments("Json")]
    [Arguments("JsonText")]
    public async Task The_update_of_a_conflict_reads_a_member_of_every_type(string type)
    {
        var schema =
            "module app; scalar Money extending Decimal; "
            + $"entity Line {{ id: Int @primary; held: {type}; }} record NewLine {{ id: Int; held: {type}; }}";

        const string Unit =
            "mutation m(lines: List<NewLine>) { insert Line l from row in lines matched by l.id { l.id = row.id l.held = row.held } "
            + "else update { l.held = row.held } }";

        await Assert.That(Filled.Diagnostics(schema, Unit)).IsEmpty();
        await Assert.That(Filled.CompileErrors(schema, Unit)).IsEmpty();
    }

    // A column of another type holds another value, so the one of its own type is read, wherever it is assigned.
    [Test]
    [Arguments("l.wide = row.n l.ratio = row.n", "excluded\".\"wide")]
    [Arguments("l.ratio = row.n l.wide = row.n", "excluded\".\"wide")]
    [Arguments("l.ratio = row.n", "ORM445")]
    public async Task The_update_of_a_conflict_reads_a_column_of_the_type_of_the_member(
        string assigned,
        string expected
    )
    {
        const string Declared =
            "module app; entity Line { id: Int @primary; wide: Long?; ratio: Double?; kept: Long?; } "
            + "record NewLine { id: Int; n: Long; }";

        var unit =
            $"mutation m(lines: List<NewLine>) {{ insert Line l from row in lines matched by l.id {{ l.id = row.id {assigned} }} "
            + "else update { l.kept = row.n } }";

        var said = string.Join('\n', Filled.Diagnostics(Declared, unit));

        await Assert
            .That(expected == "ORM445" ? said : said + Filled.Generated(Declared, unit))
            .Contains(expected);
    }

    [Test]
    [Arguments("insert Step s from row in missing { s.label = row.label }", "ORM442")]
    [Arguments("insert Step s from row in names { s.label = row }", "ORM442")]
    [Arguments("insert Step s from row in one { s.label = row.label }", "ORM442")]
    [Arguments("insert Step s from row in steps { s.label = \"a\" }", "ORM443")]
    [Arguments("insert Step s from row in steps { s.label = row }", "ORM441")]
    [Arguments("insert Step s from row in steps { s.label = row.labl }", "ORM444")]
    [Arguments("insert Step s from row in steps { s.label = steps.label }", "ORM441")]
    [Arguments("insert Step s { s.label = one }", "ORM441")]
    [Arguments("insert Step s { s.label = one.missing }", "ORM444")]
    [Arguments("insert Step s from row in steps { s.label = row.label.more }", "ORM441")]
    [Arguments(
        "with a = (insert Step s from row in steps { s.label = row.label }) insert Step t { t.label = \"a\" }",
        "ORM443"
    )]
    [Arguments(
        "insert Step s from row in steps matched by s.label { s.label = row.label } else update { s.at = row.at }",
        "ORM445"
    )]
    [Arguments("insert Step s from steps in steps { s.label = steps.label }", "ORM")]
    [Arguments("insert Step s values { s.label = \"a\" }", "from item in list")]
    [Arguments("for x in steps insert Step s { s.label = x.label }", "from item in list")]
    public async Task What_cannot_be_is_refused(string statement, string said)
    {
        var diagnostics = Filled.Diagnostics(
            Schema,
            $"mutation m(steps: List<NewStep>, one: NewStep, names: List<String>) {{ {statement} }}"
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains(said);
        await Assert.That(string.Join('\n', diagnostics)).DoesNotContain("CS8785");
    }

    // The rows of a list write no items of their own: one statement is all there is.
    [Test]
    public async Task An_insert_from_a_list_writes_no_collection_with_a_table()
    {
        var diagnostics = Filled.Diagnostics(
            "module app; record R { name: String; } "
                + "entity E { id: Int @primary; name: String; tags: Set<String>(table: \"tags\"); }",
            "mutation m(list: List<R>, tags: Set<String>) { "
                + "insert E e from row in list { e.id = 1 e.name = row.name e.tags = tags } }"
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM443");
    }

    // A member that may be null is not written where a value is required (052).
    [Test]
    [Arguments(
        "m(list: List<R>) { insert E x from row in list { x.id = row.id x.name = row.name } }"
    )]
    [Arguments("m(one: R) { insert E x { x.id = one.id x.name = one.name } }")]
    public async Task A_member_that_may_be_null_is_not_written_to_a_required_column(string mutation)
    {
        var diagnostics = Filled.Diagnostics(
            "module app; record R { id: Int; name: String?; } entity E { id: Int @primary; name: String; }",
            "mutation " + mutation
        );

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM065");
    }

    // A record that nothing reads may be declared as one that may be missing, and null is then taken (048).
    [Test]
    public async Task A_record_that_may_be_missing_and_is_not_read_is_not_guarded()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation m(one: NewStep?) { insert Step s { s.label = \"a\" } }"
        );

        await Assert.That(generated).DoesNotContain("ThrowIfNull(one)");
    }

    // Each guard of a member names what it holds, so that two of them are two names.
    [Test]
    public async Task A_record_with_several_instants_compiles()
    {
        const string Instants =
            "module app; record R { id: Int; a: DateTime; b: DateTime?; c: DateTime?; d: LocalDateTime?; f: LocalDateTime?; } "
            + "entity E { id: Int @primary; a: DateTime; b: DateTime?; c: DateTime?; d: LocalDateTime?; f: LocalDateTime?; }";
        const string Writes =
            "mutation many(list: List<R>) { insert E x from row in list "
            + "{ x.id = row.id x.a = row.a x.b = row.b x.c = row.c x.d = row.d x.f = row.f } } "
            + "mutation one(r: R) { insert E x { x.id = r.id x.a = r.a x.b = r.b x.c = r.c x.d = r.d x.f = r.f } } "
            + "mutation both(r: R, list: List<R>) { with f = (insert E y { y.id = r.id y.a = r.a y.b = r.b }) "
            + "insert E x from row in list { x.id = row.id x.a = row.a x.b = row.b x.c = r.c } }";

        await Assert.That(Filled.Diagnostics(Instants, Writes)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Instants, Writes)).IsEmpty();
    }

    [Test]
    [Arguments(
        "mutation m(one: optional NewStep) { insert Step s { s.label = one.label } }",
        "ORM062"
    )]
    [Arguments(
        "mutation m(x: optional List<NewStep>) { insert Step s from row in x { s.label = row.label } }",
        "ORM062"
    )]
    [Arguments("mutation m(x: Bag<NewStep>) { insert Step s { s.label = \"a\" } }", "ORM330")]
    [Arguments("mutation m(one: NewStep?) { insert Step s { s.label = one.label } }", "ORM441")]
    [Arguments(
        "mutation m(x: List<NewStep>?) { insert Step s from row in x { s.label = row.label } }",
        "ORM333"
    )]
    public async Task A_parameter_of_a_record_is_of_a_mutation_and_is_there(string unit, string id)
    {
        var diagnostics = Filled.Diagnostics(Schema, unit);

        await Assert.That(string.Join('\n', diagnostics)).Contains(id);
    }

    [Test]
    [Arguments("query q(one: NewStep) { from s in Step where s.label == one.label select s }")]
    [Arguments("query q(one: NewStep) { from s in Step where s.label == one select s }")]
    public async Task A_record_is_read_by_a_mutation_that_is_given_one(string unit)
    {
        var diagnostics = Filled.Diagnostics(Schema, unit);

        await Assert.That(string.Join('\n', diagnostics)).Contains("ORM441");
    }

    // SQLite joins at most 64 tables, and each member of the items is a list that the statement joins.
    [Test]
    [Arguments(64, false)]
    [Arguments(65, true)]
    public async Task An_insert_reads_no_more_members_than_a_database_joins(
        int members,
        bool isRefused
    )
    {
        var numbers = Enumerable.Range(0, members).ToList();
        var declared = string.Concat(numbers.Select(x => $"m{x}: Int; "));
        var columns = string.Concat(numbers.Select(x => $"c{x}: Int; "));
        var assigned = string.Join(' ', numbers.Select(x => $"e.c{x} = row.m{x}"));
        var schema =
            $"module app; record R {{ {declared}}} entity E {{ id: Long @primary @generated; {columns}}}";

        var said = string.Join(
            '\n',
            Filled.Diagnostics(
                schema,
                $"mutation m(list: List<R>) {{ insert E e from row in list {{ {assigned} }} }}"
            )
        );

        await Assert.That(said.Contains("ORM443", StringComparison.Ordinal)).IsEqualTo(isRefused);
    }
}
