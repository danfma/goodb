using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>matched by … else</c> (083): removed <c>on conflict</c> (<c>ORM105</c>) and new-form rules.</summary>
public sealed class MatchedByTests
{
    private const string Schema = """
        module shop

        entity Item {
          id: Int @primary
          code: String @unique
          stock: Int
          name: String
          note: String?
          active: Bool
          owner: Owner
          shelf: Int

          rules {
            unique(owner, shelf)
            unique(code, where: active == true, name: "item_active_code_idx")
          }
        }

        entity Owner { id: Int @primary; name: String; items: Set<Item> }

        record ItemRow {
          id: Int
          code: String
          stock: Int
          name: String
          active: Bool
          owner: Int
          shelf: Int
        }

        entity Account {
          tenant: Int
          code: String
          email: String @unique
          label: String

          rules {
            primary(tenant, code)
          }
        }
        """;

    private const string Parameters =
        "id: Int, code: String, stock: Int, name: String, active: Bool, owner: Int";

    private const string Block =
        "{ i.id = id; i.code = code; i.stock = stock; i.name = name; i.active = active; i.owner.id = owner; i.shelf = 1 }";

    private const string ListBlock =
        "{ i.id = row.id; i.code = row.code; i.stock = row.stock; i.name = row.name; i.active = row.active; i.owner.id = row.owner; i.shelf = row.shelf }";

    private const string PartSchema = """
        module league
        entity Team { id: Uuid @primary; name: String }
        entity Seat { zone: Int; number: Int; rules { primary(zone, number) } }
        entity Mark { team: Team; id: Uuid; amount: Decimal; rules { primary(team, id) } }
        entity Tally { id: Int @primary; seat: Seat @unique; amount: Decimal }
        entity Pin { id: Uuid @primary; team: Team? @unique; amount: Decimal }
        entity Gate { id: Int @primary; seat: Seat; amount: Decimal; rules { unique(seat.zone) } }
        entity Player { id: Uuid @primary; zone: Int; rules { unique(zone, id) } }
        entity Locker { id: Int @primary; player: Player by (zone, id) @unique; amount: Decimal }

        """;

    [Test]
    [Arguments("on conflict ignore", "'else discard'")]
    [Arguments("on conflict (i.id) ignore", "'matched by i.id'")]
    [Arguments("on conflict (i.id) ignore", "'else discard'")]
    [Arguments("on conflict (i.code) keep returning i", "'matched by i.code'")]
    [Arguments("on conflict (i.code) keep returning i", "'else keep'")]
    [Arguments(
        "on conflict (i.code) where i.active == true update { i.name = name }",
        "'matched by i.code where i.active == true'"
    )]
    [Arguments(
        "on conflict (i.code) where i.active == true update { i.name = name }",
        "'else update { … }'"
    )]
    [Arguments("returning i on conflict (i.id) ignore", "'matched by i.id'")]
    public async Task On_conflict_is_removed_with_ORM105_showing_the_new_form(
        string oldTail,
        string expected
    )
    {
        var unit = $"mutation m({Parameters}) {{ insert Item i {Block} {oldTail} }}";
        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM105 ");
        await Assert.That(diagnostics[0]).Contains(expected);
    }

    [Test]
    [Arguments("update Item i where i.id == id set { i.name = \"a\" } on conflict (i.id) ignore")]
    [Arguments("delete Item i where i.id == id on conflict (i.id) ignore")]
    public async Task On_conflict_after_update_or_delete_is_ORM105(string body)
    {
        var diagnostics = Diagnostics($"mutation m({Parameters}) {{ {body} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM105 ");
    }

    [Test]
    [Arguments("", "else discard", "ON CONFLICT DO NOTHING")]
    [Arguments("matched by i.id", "else discard", "ON CONFLICT (\"id\") DO NOTHING")]
    [Arguments("matched by i.code", "else discard", "ON CONFLICT (\"code\") DO NOTHING")]
    [Arguments(
        "matched by i.owner, i.shelf",
        "else discard",
        "ON CONFLICT (\"owner_id\", \"shelf\") DO NOTHING"
    )]
    [Arguments(
        "matched by i.code where i.active == true",
        "else discard",
        "ON CONFLICT (\"code\") WHERE \"active\" = TRUE DO NOTHING"
    )]
    [Arguments("matched by i.id", "else keep returning i", "ON CONFLICT (\"id\") DO NOTHING")]
    [Arguments(
        "matched by i.id",
        "else update { i.name = name; i.stock += stock }",
        "ON CONFLICT (\"id\") DO UPDATE SET \"name\" = $8, \"stock\" = \"i\".\"stock\" + $9"
    )]
    public async Task Plain_insert_with_matched_by_emits_expected_sql(
        string matchedBy,
        string tail,
        string expectedSql
    )
    {
        var prefix = matchedBy.Length == 0 ? string.Empty : matchedBy + " ";
        var unit = $"mutation m({Parameters}) {{ insert Item i {prefix}{Block} {tail} }}";

        await Assert.That(Diagnostics(unit)).IsEmpty();
        await Assert.That(Generated(unit)).Contains(expectedSql);
    }

    [Test]
    [Arguments("", "else discard", "ON CONFLICT DO NOTHING")]
    [Arguments("matched by i.id", "else discard returning i", "ON CONFLICT (\"id\") DO NOTHING")]
    [Arguments(
        "matched by i.id",
        "else keep returning i order by row",
        "ON CONFLICT (\"id\") DO NOTHING"
    )]
    [Arguments(
        "matched by i.code",
        "else update { i.name = row.name; i.stock += row.stock } returning i order by row",
        "ON CONFLICT (\"code\") DO UPDATE SET"
    )]
    public async Task List_insert_with_matched_by_emits_expected_sql(
        string matchedBy,
        string tail,
        string expectedSql
    )
    {
        var prefix = matchedBy.Length == 0 ? string.Empty : matchedBy + " ";

        var unit =
            $"mutation m(rows: List<ItemRow>) {{ insert Item i from row in rows {prefix}{ListBlock} {tail} }}";

        await Assert.That(Diagnostics(unit)).IsEmpty();
        await Assert.That(Generated(unit)).Contains(expectedSql);
    }

    [Test]
    [Arguments(
        "insert Item i matched by i.id { i.id = id; i.code = code; i.stock = stock; i.name = name; i.active = active; i.owner.id = owner; i.shelf = 1 }"
    )]
    [Arguments(
        "insert Item i { i.id = id; i.code = code; i.stock = stock; i.name = name; i.active = active; i.owner.id = owner; i.shelf = 1 } else keep returning i"
    )]
    [Arguments(
        "insert Item i { i.id = id; i.code = code; i.stock = stock; i.name = name; i.active = active; i.owner.id = owner; i.shelf = 1 } else update { i.name = name }"
    )]
    [Arguments(
        "insert Item i { i.id = id; i.code = code; i.stock = stock; i.name = name; i.active = active; i.owner.id = owner; i.shelf = 1 } returning i else discard"
    )]
    [Arguments("delete Item i matched by i.id")]
    [Arguments("delete Item i where i.id == id else discard")]
    [Arguments("update Item i where i.id == id set { i.name = name } else discard")]
    public async Task Missing_or_misplaced_matched_by_or_else_is_ORM590(string body)
    {
        var diagnostics = Diagnostics($"mutation m({Parameters}) {{ {body} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM590 ");
    }

    [Test]
    public async Task Assigning_primary_key_in_else_update_is_ORM592_when_not_in_matched_by()
    {
        var unit =
            $"mutation m({Parameters}) {{ insert Item i matched by i.code {Block} else update {{ i.id = id }} }}";

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM592 ");
    }

    [Test]
    public async Task Assigning_part_of_composite_primary_key_in_else_update_is_ORM592()
    {
        var unit = """
            mutation m(tenant: Int, code: String, email: String, label: String) {
              insert Account a matched by a.email {
                a.tenant = tenant
                a.code = code
                a.email = email
                a.label = label
              } else update {
                a.code = code
              }
            }
            """;

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM592 ");
    }

    [Test]
    public async Task Assigning_primary_key_when_it_is_matched_by_is_ORM091_not_ORM592()
    {
        var unit =
            $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} else update {{ i.id = id }} }}";

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM091 ");
    }

    [Test]
    public async Task Same_copies_all_non_key_non_overwrite_assignments_with_identical_sql()
    {
        var withSame =
            $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} else update same }}";

        var explicitUpdate =
            $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} else update {{ i.code = code; i.stock = stock; i.name = name; i.active = active; i.owner.id = owner; i.shelf = 1 }} }}";

        await Assert.That(Diagnostics(withSame)).IsEmpty();
        await Assert.That(Generated(withSame)).IsEqualTo(Generated(explicitUpdate));
    }

    [Test]
    public async Task Same_with_unique_target_skips_both_primary_key_and_matched_by()
    {
        var withSame =
            $"mutation m({Parameters}) {{ insert Item i matched by i.code {Block} else update same }}";

        var explicitUpdate =
            $"mutation m({Parameters}) {{ insert Item i matched by i.code {Block} else update {{ i.stock = stock; i.name = name; i.active = active; i.owner.id = owner; i.shelf = 1 }} }}";

        await Assert.That(Diagnostics(withSame)).IsEmpty();
        await Assert.That(Generated(withSame)).IsEqualTo(Generated(explicitUpdate));
    }

    [Test]
    public async Task Same_with_except_and_overriding_block_matches_explicit_sql()
    {
        var withSame =
            $"mutation m({Parameters}) {{ insert Item i matched by i.code {Block} else update same except i.owner, i.shelf {{ i.stock += stock }} }}";

        var explicitUpdate =
            $"mutation m({Parameters}) {{ insert Item i matched by i.code {Block} else update {{ i.name = name; i.active = active; i.stock += stock }} }}";

        await Assert.That(Diagnostics(withSame)).IsEmpty();
        await Assert.That(Generated(withSame)).IsEqualTo(Generated(explicitUpdate));
    }

    [Test]
    public async Task Same_skips_overwrite_assignments_and_refuses_except_on_them()
    {
        const string GenSchema = """
            module gen
            entity Entry { id: Long @primary @generated; name: String; code: String @unique }
            """;

        const string Good = """
            mutation m(id: Long, name: String, code: String) {
              insert Entry e matched by e.code {
                overwrite e.id = id
                e.name = name
                e.code = code
              } else update same
            }
            """;

        const string BadExcept = """
            mutation m(id: Long, name: String, code: String) {
              insert Entry e matched by e.code {
                overwrite e.id = id
                e.name = name
                e.code = code
              } else update same except e.id
            }
            """;

        var goodResult = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/gen.goql", $"{GenSchema}\n{Good}"))
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult();

        var badResult = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/gen.goql", $"{GenSchema}\n{BadExcept}"))
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult();

        await Assert.That(goodResult.Diagnostics).IsEmpty();
        await Assert.That(badResult.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM591"]);
    }

    [Test]
    public async Task Diagnostic_on_assignment_copied_by_same_points_at_insert_line()
    {
        const string Unit = """
            mutation m(rows: List<ItemRow>) {
              insert Item i from row in rows matched by i.id {
                i.id = row.id
                i.code = row.code
                i.stock = row.stock
                i.name = row.name + "!"
                i.active = row.active
                i.owner.id = row.owner
                i.shelf = row.shelf
              } else update same
            }
            """;

        var diag = Driver(Unit).Diagnostics.Single();
        var line = diag.Location.GetLineSpan().StartLinePosition.Line;
        var sourceLines = $"{Schema}\n{Unit}".Split('\n');

        await Assert.That(diag.Id).IsEqualTo("ORM445");
        await Assert.That(sourceLines[line]).Contains("i.name = row.name + \"!\"");
    }

    [Test]
    [Arguments("i.id", "else update same except i.id")]
    [Arguments("i.code", "else update same except i.id")]
    [Arguments("i.code", "else update same except i.code")]
    [Arguments("i.id", "else update same except i.note")]
    [Arguments("i.id", "else update same except i.name { i.name = name }")]
    [Arguments("i.id", "else update same except i.name, i.name")]
    public async Task Invalid_except_member_is_ORM591(string matchedBy, string tail)
    {
        var unit =
            $"mutation m({Parameters}) {{ insert Item i matched by {matchedBy} {Block} {tail} }}";

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM591 ");
    }

    [Test]
    public async Task Else_update_with_neither_same_nor_block_is_ORM059()
    {
        var unit =
            $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} else update }}";

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM059 ");
    }

    [Test]
    public async Task Same_that_leaves_no_assignments_is_ORM059()
    {
        var unit = """
            mutation m(id: Int, name: String) {
              insert Owner o matched by o.id {
                o.id = id
                o.name = name
              } else update same except o.name
            }
            """;

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM059 ");
    }

    [Test]
    [Arguments("name: String?", "name")]
    [Arguments("name: String?", "(name)")]
    [Arguments("name: NewTag", "name.label")]
    [Arguments("name: String", "null, t.kind == 1")]
    [Arguments("name: String", "(id > 0 ? null : name)")]
    public async Task A_key_value_of_an_update_that_may_be_missing_is_ORM590(
        string parameter,
        string value
    )
    {
        var unit = $$"""
            entity Tag { id: Int @primary; label: String? @unique; kind: Int?; hits: Int; rules { unique(label, kind) } }
            record NewTag { label: String? }
            mutation m(id: Int, {{parameter}}) {
              update Tag t matched by t.label == {{value}} { t.hits += 1 } else insert { t.id = id; t.hits = 1 }
            }
            """;

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM590 ");
        await Assert.That(diagnostics[0]).Contains("may be missing");
    }

    [Test]
    [Arguments("label")]
    [Arguments("(label)")]
    public async Task A_key_value_of_a_binding_that_may_be_missing_is_ORM590(string value)
    {
        var unit = $$"""
            entity Tag { id: Int @primary; label: String? @unique; hits: Int }
            mutation m(id: Int) {
              atomic {
                with label = (insert Tag a { a.id = id; a.hits = 0 } returning a.label)
                update Tag t matched by t.label == {{value}} { t.hits += 1 } else insert { t.id = 2; t.hits = 1 }
              }
            }
            """;

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM590 ");
        await Assert.That(diagnostics[0]).Contains("may be missing");
    }

    [Test]
    public async Task Except_without_same_is_ORM590()
    {
        var unit =
            $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} else update except i.name {{ i.stock = stock }} }}";

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM590 ");
    }

    [Test]
    public async Task Else_update_if_emits_where_on_do_update_and_nullable_result()
    {
        var unit =
            $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} else update same if i.stock < stock returning i }}";

        await Assert.That(Diagnostics(unit)).IsEmpty();

        var generated = Generated(unit);
        await Assert.That(generated).Contains("ValueTask<Item?> M(");
        await Assert.That(generated).Contains("DO UPDATE SET");
        await Assert.That(generated).Contains("WHERE \"i\".\"stock\" < $");
        await Assert.That(generated).Contains("QuerySingleOrDefaultAsync");
    }

    [Test]
    public async Task Else_update_if_else_keep_emits_non_nullable_result_and_keep_batch()
    {
        var unit =
            $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} else update same if i.stock < stock else keep returning i }}";

        await Assert.That(Diagnostics(unit)).IsEmpty();

        var generated = Generated(unit);
        await Assert.That(generated).Contains("ValueTask<Item> M(");
        await Assert.That(generated).Contains("StatementBatch");
        await Assert.That(generated).Contains("WHERE \"i\".\"stock\" < $");
    }

    [Test]
    public async Task List_else_update_if_counts_duplicate_keys_on_both_databases()
    {
        var unit =
            $"mutation m(rows: List<ItemRow>) {{ insert Item i from row in rows matched by i.id {ListBlock} else update same if i.stock <= row.stock else keep returning i order by row }}";

        await Assert.That(Diagnostics(unit)).IsEmpty();

        var generated = Generated(unit);
        await Assert.That(generated).Contains("row_number() OVER (PARTITION BY");
        await Assert.That(generated).Contains("goodb-duplicate-key|shop.Item|id|rows|");
        await Assert.That(generated).Contains("WHERE \"i\".\"stock\" <= \"excluded\".\"stock\"");
        await Assert.That(generated).Contains("StatementBatch");
        await Assert.That(generated).DoesNotContain("DuplicateKeyInList =");
    }

    [Test]
    public async Task Unconditional_list_else_update_maps_21000_without_window_function_on_postgres()
    {
        var unit =
            $"mutation m(rows: List<ItemRow>) {{ insert Item i from row in rows matched by i.id {ListBlock} else update same }}";

        await Assert.That(Diagnostics(unit)).IsEmpty();

        var generated = Generated(unit);

        await Assert
            .That(generated)
            .Contains(
                "DuplicateKeyInList = rows.Count > 1 ? static __cause => new global::Goodb.Abstractions.Sessions.DuplicateKeyInListException(\"shop.Item\", new[] { \"id\" }, position: null, parameter: nameof(rows), innerException: __cause) : null"
            );

        await Assert.That(generated).Contains("goodb-duplicate-key|shop.Item|id|rows|");
    }

    [Test]
    public async Task List_upsert_calling_function_in_returning_uses_window_function_on_postgres()
    {
        const string source =
            Schema
            + "\nfunction norm(value: String): String = \"lower\"\n"
            + $"mutation m(rows: List<ItemRow>) {{ insert Item i from row in rows matched by i.id {ListBlock} else update same returning {{ i.id; label = norm(i.code) }} }}";

        var result = RunRaw(source);

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = result.WithSql(".commands.g.cs");

        await Assert.That(generated).Contains("row_number() OVER (PARTITION BY");
        await Assert.That(generated).DoesNotContain("DuplicateKeyInList =");
    }

    [Test]
    public async Task Plain_list_insert_and_single_row_upsert_do_not_set_DuplicateKeyInList()
    {
        var plainList =
            $"mutation m1(rows: List<ItemRow>) {{ insert Item i from row in rows {ListBlock} }}";

        var singleUpsert =
            $"mutation m2(id: Int, code: String, stock: Int, name: String, active: Bool, owner: Int, shelf: Int) {{ insert Item i matched by i.id {Block} else update same }}";

        await Assert.That(Diagnostics(plainList)).IsEmpty();
        await Assert.That(Diagnostics(singleUpsert)).IsEmpty();

        await Assert.That(Generated(plainList)).DoesNotContain("DuplicateKeyInList");
        await Assert.That(Generated(singleUpsert)).DoesNotContain("DuplicateKeyInList");
    }

    [Test]
    public async Task List_upsert_reading_json_value_emits_DuplicateKeyInList()
    {
        const string JsonSchema = """
            module shop
            entity Doc { id: Int @primary; payload: Json; label: String? }
            record DocRow { id: Int; payload: Json }
            mutation m(rows: List<DocRow>) {
              insert Doc d from row in rows matched by d.id {
                d.id = row.id
                d.payload = row.payload
              } else update {
                d.label = d.payload["label"] as String
              }
            }
            """;

        var result = RunRaw(JsonSchema);

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = result.WithSql(".commands.g.cs");

        await Assert.That(generated).Contains("DuplicateKeyInList = rows.Count > 1");
        await Assert.That(generated).Contains("goodb-duplicate-key|shop.Doc|id|rows|");
    }

    [Test]
    public async Task List_upsert_reading_guarded_shared_part_emits_DuplicateKeyInList()
    {
        const string SharedPartSchema = """
            module shop
            entity Room { tenant_id: Int; code: Int; rules { primary(tenant_id, code) } }
            entity Box {
              id: Int @primary
              tenant: Int?
              spot: Int?
              label: Int?
              room: Room? by (tenant_id shared with tenant, code shared with spot)
            }
            record BoxRow { id: Int }
            mutation m(rows: List<BoxRow>) {
              insert Box b from row in rows matched by b.id {
                b.id = row.id
              } else update {
                b.label = b.room.code
              }
            }
            """;

        var result = RunRaw(SharedPartSchema);

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = result.WithSql(".commands.g.cs");

        await Assert.That(generated).Contains("DuplicateKeyInList = rows.Count > 1");

        await Assert
            .That(generated)
            .Contains(
                """
                DO UPDATE SET "label" = CASE WHEN "b"."tenant" IS NOT NULL AND "b"."spot" IS NOT NULL THEN "b"."spot" END
                """
            );
    }

    [Test]
    [Arguments("else update same if stock > 0")]
    [Arguments("else update same else keep returning i")]
    [Arguments("else update same else discard")]
    [Arguments("else discard if i.stock > 0")]
    [Arguments("else keep if i.stock > 0 returning i")]
    [Arguments("else update same if i.stock > 0 else update { i.name = name }")]
    public async Task Invalid_if_or_trailing_else_is_ORM594(string tail)
    {
        var unit = $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} {tail} }}";
        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM594 ");
    }

    [Test]
    public async Task List_if_reading_only_incoming_item_is_ORM594()
    {
        var unit =
            $"mutation m(rows: List<ItemRow>) {{ insert Item i from row in rows matched by i.id {ListBlock} else update same if row.stock > 0 }}";

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM594 ");
    }

    [Test]
    [Arguments("else update same if i.owner.name == name")]
    [Arguments("else update same if any(from o in Owner where o.id == i.owner)")]
    public async Task Navigation_or_subquery_in_if_is_ORM093(string tail)
    {
        var unit = $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} {tail} }}";
        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM093 ");
    }

    [Test]
    public async Task Aggregate_in_if_is_ORM093()
    {
        var unit =
            "mutation m(id: Int, name: String) { insert Owner o matched by o.id { o.id = id; o.name = name } else update same if count(o.items) > 0 }";

        var diagnostics = Diagnostics(unit);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM093 ");
    }

    [Test]
    public async Task Conditional_else_update_without_keep_is_refused_in_with_and_for_lone_optional_member()
    {
        var bound =
            $"mutation m({Parameters}) {{ with x = (insert Item i matched by i.id {Block} else update same if i.stock < stock); insert Owner o {{ o.id = owner; o.name = name }} }}";

        var loneOptional =
            $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} else update same if i.stock < stock returning i.note }}";

        var withKeep =
            $"mutation m({Parameters}) {{ atomic {{ with x = (insert Item i matched by i.id {Block} else update same if i.stock < stock else keep); insert Owner o {{ o.id = owner; o.name = name }} }} }}";

        await Assert
            .That(Diagnostics(bound).Select(x => x.Split(' ')[0]))
            .IsEquivalentTo(["ORM092"]);

        await Assert
            .That(Diagnostics(loneOptional).Select(x => x.Split(' ')[0]))
            .IsEquivalentTo(["ORM093"]);

        await Assert.That(Diagnostics(withKeep)).IsEmpty();
    }

    [Test]
    public async Task Conditional_else_update_else_keep_requires_returning_and_reliable_list_target()
    {
        var noReturning =
            $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} else update same if i.stock < stock else keep }}";

        var partialInList =
            $"mutation m(rows: List<ItemRow>) {{ insert Item i from row in rows matched by i.code where i.active == true {ListBlock} else update same if i.stock < row.stock else keep returning i }}";

        await Assert
            .That(Diagnostics(noReturning).Select(x => x.Split(' ')[0]))
            .IsEquivalentTo(["ORM581"]);

        await Assert
            .That(Diagnostics(partialInList).Select(x => x.Split(' ')[0]))
            .IsEquivalentTo(["ORM582"]);
    }

    [Test]
    public async Task Update_matched_by_else_insert_emits_single_insert_on_conflict_do_update()
    {
        const string Unit = """
            mutation visit(id: Int, code: String, stock: Int, name: String, active: Bool, owner: Int) {
              update Item i matched by i.code == code {
                i.name = name
                i.stock += stock
              } else insert same {
                i.id = id
                i.stock = stock
                i.active = active
                i.owner.id = owner
                i.shelf = 1
              }
              returning i
            }
            """;

        await Assert.That(Diagnostics(Unit)).IsEmpty();

        var generated = Generated(Unit);
        await Assert.That(generated).Contains("ValueTask<Item> Visit(");
        await Assert.That(generated).Contains("INSERT INTO \"shop\".\"item\" AS \"i\"");
        await Assert.That(generated).Contains("ON CONFLICT (\"code\") DO UPDATE SET");
        await Assert.That(generated).DoesNotContain("UPDATE \"shop\".\"item\"");
    }

    [Test]
    public async Task Update_matched_by_else_insert_without_returning_returns_int()
    {
        const string Unit = """
            mutation visit(id: Int, code: String, stock: Int, name: String, active: Bool, owner: Int) {
              update Item i matched by i.code == code {
                i.name = name
                i.stock += stock
              } else insert same {
                i.id = id
                i.stock = stock
                i.active = active
                i.owner.id = owner
                i.shelf = 1
              }
            }
            """;

        await Assert.That(Diagnostics(Unit)).IsEmpty();

        var generated = Generated(Unit);
        await Assert.That(generated).Contains("ValueTask<int> Visit(");
        await Assert.That(generated).Contains("ExecuteWriteAsync");
        await Assert.That(generated).Contains("ON CONFLICT (\"code\") DO UPDATE SET");
    }

    [Test]
    [Arguments("i.stock += stock", "i.name = name")]
    [Arguments("i.stock -= stock", "i.name = name")]
    [Arguments("i.note ??= name", "i.name = name; i.stock = stock")]
    [Arguments("i.name = i.name + \"!\"", "i.stock = stock")]
    public async Task Else_insert_same_refuses_stored_row_change_with_ORM593_until_overridden_or_excepted(
        string updateAssignment,
        string extraInsertAssignments
    )
    {
        var unit = $$"""
            mutation m({{Parameters}}) {
              update Item i matched by i.code == code {
                {{updateAssignment}}
              } else insert same {
                i.id = id
                i.active = active
                i.owner.id = owner
                i.shelf = 1
                {{extraInsertAssignments}}
              }
            }
            """;

        var diagnostics = Diagnostics(unit);

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("ORM593 ", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    public async Task Else_insert_same_except_silences_ORM593_on_optional_member()
    {
        const string Unit = """
            mutation m(id: Int, code: String, stock: Int, name: String, active: Bool, owner: Int) {
              update Item i matched by i.code == code {
                i.name = name
                i.note ??= name
              } else insert same except i.note {
                i.id = id
                i.stock = stock
                i.active = active
                i.owner.id = owner
                i.shelf = 1
              }
            }
            """;

        await Assert.That(Diagnostics(Unit)).IsEmpty();
    }

    [Test]
    public async Task Update_matched_by_else_insert_requires_all_required_members_for_new_row()
    {
        const string Unit = """
            mutation m(id: Int, code: String, name: String) {
              update Item i matched by i.code == code {
                i.name = name
              } else insert same {
                i.id = id
              }
            }
            """;

        var diagnostics = Diagnostics(Unit);

        await Assert
            .That(diagnostics.Any(x => x.StartsWith("ORM026 ", System.StringComparison.Ordinal)))
            .IsTrue();
    }

    [Test]
    [Arguments("update Item i matched by i.code == code { i.name = name }")]
    [Arguments(
        "update Item i from row in rows matched by i.id == row.id { i.name = row.name } else insert same"
    )]
    [Arguments(
        "update Item i matched by i.code != code { i.name = name } else insert { i.id = id }"
    )]
    [Arguments("update Item i matched by i.code { i.name = name } else insert { i.id = id }")]
    public async Task Invalid_update_matched_by_form_is_ORM590(string body)
    {
        var diagnostics = Diagnostics(
            $"mutation m({Parameters}, rows: List<ItemRow>) {{ {body} }}"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM590 ");
    }

    [Test]
    [Arguments(
        "update Item i matched by i.code == code if i.stock > 0 { i.name = name } else insert same"
    )]
    [Arguments("update Item i matched by i.code == code { i.name = name } else keep returning i")]
    [Arguments("update Item i matched by i.code == code { i.name = name } else discard")]
    [Arguments(
        "update Item i matched by i.code == code { i.name = name } else insert same if i.stock > 0"
    )]
    [Arguments(
        "update Item i matched by i.code == code { i.name = name } else insert same else keep"
    )]
    public async Task Conditional_or_keep_discard_on_update_matched_by_is_ORM594(string body)
    {
        var diagnostics = Diagnostics($"mutation m({Parameters}) {{ {body} }}");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM594 ");
    }

    [Test]
    public async Task Subquery_in_conditional_if_reports_ORM093_with_mutation_name()
    {
        var diagnostics = Diagnostics(
            """
            mutation guarded(id: Int, code: String, name: String, stock: Int) {
              insert Item i matched by i.code {
                i.id = id
                i.code = code
                i.name = name
                i.stock = stock
              } else update same if (from o in Owner select o)
            }
            """
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);

        await Assert
            .That(diagnostics[0])
            .StartsWith(
                "ORM093 Mutation 'guarded': 'if' in 'else update' cannot contain a subquery"
            );
    }

    [Test]
    [Arguments("else update { i.name = name } if i.stock < stock", 30)]
    [Arguments("else update same { i.name = name } if i.stock < stock", 35)]
    public async Task If_after_else_update_block_reports_ORM590_at_if(
        string tail,
        int expectedColumn
    )
    {
        var unit =
            $"mutation m({Parameters}) {{\n"
            + $"  insert Item i matched by i.id {Block}\n"
            + $"  {tail}\n"
            + "}";

        var source = $"{Schema}\n{unit}";
        var diagnostic = RunRaw(source).Diagnostics.Single();
        var span = diagnostic.Location.GetLineSpan();
        var expectedLine = Schema.Split('\n').Length + 2;

        await Assert.That(diagnostic.Id).IsEqualTo("ORM590");

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo("Mutation 'm': 'if' comes before the '{ … }' block of 'else update'");

        await Assert.That(span.StartLinePosition.Line).IsEqualTo(expectedLine);
        await Assert.That(span.StartLinePosition.Character).IsEqualTo(expectedColumn + 2);
        await Assert.That(span.EndLinePosition.Character).IsEqualTo(expectedColumn + 4);
    }

    [Test]
    [Arguments("else update same if i.stock < stock if i.name != name")]
    [Arguments("else update if i.stock < stock { i.name = name } if i.name != name")]
    public async Task Second_if_on_else_update_reports_ORM590(string tail)
    {
        var unit = $"mutation m({Parameters}) {{ insert Item i matched by i.id {Block} {tail} }}";
        var diagnostic = Driver(unit).Diagnostics.Single();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM590");

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo("Mutation 'm': only one 'if' stands on 'else update'");
    }

    [Test]
    [Arguments("s.ref == row.ref", "write 's.ref.id == row.ref'", 30, 32)]
    [Arguments("row.ref == s.ref", "write 'row.ref == s.ref.id'", 32, 34)]
    [Arguments("s.ref != row.ref", "write 's.ref.id != row.ref'", 30, 32)]
    [Arguments("s.ref == row.ref + 1", "compare a part such as 's.ref.id' instead", 30, 32)]
    public async Task Shared_reference_compared_in_if_reports_ORM634_with_command_names_and_position(
        string condition,
        string expectedAdvice,
        int expectedStartColumn,
        int expectedEndColumn
    )
    {
        const string SharedSchema =
            "module shop\n"
            + "entity Target { id: Int @primary; tenant: Int; rules { unique(tenant, id) } }\n"
            + "entity Slot {\n"
            + "  id: Int @primary\n"
            + "  tenant: Int\n"
            + "  ref: Target by (tenant shared, id)\n"
            + "  note: String; rules { unique(tenant, ref) }\n"
            + "}\n"
            + "record SlotRow { id: Int; tenant: Int; ref: Int; note: String }\n";

        var unit =
            "mutation sync(rows: List<SlotRow>) {\n"
            + "  insert Slot s from row in rows matched by s.id {\n"
            + "    s.id = row.id\n"
            + "    s.tenant = row.tenant\n"
            + "    s.ref.id = row.ref\n"
            + "    s.note = row.note\n"
            + $"  }} else update same if {condition}\n"
            + "}\n";

        var diagnostic = RunRaw(SharedSchema + unit).Diagnostics.Single();
        var span = diagnostic.Location.GetLineSpan();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM634");

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains(expectedAdvice);

        await Assert.That(span.StartLinePosition.Line).IsEqualTo(15);
        await Assert.That(span.StartLinePosition.Character).IsEqualTo(expectedStartColumn);
        await Assert.That(span.EndLinePosition.Character).IsEqualTo(expectedEndColumn);
    }

    [Test]
    public async Task Shared_reference_works_in_matched_by_and_in_if_with_id()
    {
        const string SharedSchema =
            "module shop\n"
            + "entity Target { id: Int @primary; tenant: Int; rules { unique(tenant, id) } }\n"
            + "entity Slot {\n"
            + "  id: Int @primary\n"
            + "  tenant: Int\n"
            + "  ref: Target by (tenant shared, id)\n"
            + "  note: String\n"
            + "  rules { unique(tenant, ref) }\n"
            + "}\n"
            + "record SlotRow { id: Int; tenant: Int; ref: Int; note: String }\n"
            + "mutation by_ref(id: Int, tenant: Int, value: Target, note: String) {\n"
            + "  update Slot s matched by s.tenant == tenant, s.ref == value {\n"
            + "    s.note = note\n"
            + "  } else insert same { s.id = id }\n"
            + "}\n"
            + "mutation sync(rows: List<SlotRow>) {\n"
            + "  insert Slot s from row in rows matched by s.id {\n"
            + "    s.id = row.id\n"
            + "    s.tenant = row.tenant\n"
            + "    s.ref.id = row.ref\n"
            + "    s.note = row.note\n"
            + "  } else update same if s.ref.id == row.ref\n"
            + "}\n";

        await Assert.That(RunRaw(SharedSchema).Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Composite_key_reference_compared_with_plain_value_reports_ORM634()
    {
        const string CompositeSchema =
            "module shop\n"
            + "entity Pair { a: Int; b: Int; rules { primary(a, b) } }\n"
            + "entity Slot { id: Int @primary; ref: Pair }\n"
            + "query q(n: Int) { from s in Slot where s.ref == n select s }\n";

        var diagnostic = RunRaw(CompositeSchema).Diagnostics.Single();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM634");

        await Assert.That(diagnostic.GetMessage(CultureInfo.InvariantCulture)).Contains("PairKey");
    }

    [Test]
    public async Task Let_binding_of_a_shared_reference_compared_with_plain_value_reports_ORM634()
    {
        const string LetSchema =
            "module shop\n"
            + "entity Target { id: Int @primary; tenant: Int; rules { unique(tenant, id) } }\n"
            + "entity Slot { id: Int @primary; tenant: Int; ref: Target by (tenant shared, id) }\n"
            + "query q(n: Int) { from s in Slot let r = s.ref; where r == n select s }\n";

        var diagnostic = RunRaw(LetSchema).Diagnostics.Single();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM634");

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains("TargetKey");
    }

    [Test]
    [Arguments(
        "mutation m(team: Uuid, id: Uuid, plus: Decimal) { update Mark m matched by m.team.id == team, m.id == id { m.amount += plus } else insert same { m.amount = plus } returning { m.amount } }",
        "ON CONFLICT (\"team_id\", \"id\") DO UPDATE SET \"amount\" = goodb_decimal_fit(goodb_decimal_add(\"m\".\"amount\""
    )]
    [Arguments(
        "mutation m(id: Int, zone: Int, number: Int, plus: Decimal) { update Tally t matched by t.seat.zone == zone, t.seat.number == number { t.amount += plus } else insert { t.id = id; t.amount = plus } }",
        "ON CONFLICT (\"seat_zone\", \"seat_number\") DO UPDATE SET \"amount\" = goodb_decimal_fit(goodb_decimal_add(\"t\".\"amount\""
    )]
    public async Task A_part_of_a_reference_is_taken_in_matched_by_of_an_update(
        string unit,
        string expectedSql
    )
    {
        await Assert.That(PartDiagnostics(unit)).IsEmpty();

        var generated = string.Join('\n', RunRaw(PartSchema + unit).GeneratedTrees);

        await Assert.That(generated).Contains(expectedSql);
    }

    [Test]
    [Arguments("team: Uuid", "team", "assign by parts as 'm.team.id == team'")]
    [Arguments("team: Uuid", "\"a\"", "assign by parts as 'm.team.id == …'")]
    [Arguments(
        "team: Uuid?, other: Uuid",
        "(team ?? other)",
        "assign by parts as 'm.team.id == …'"
    )]
    public async Task ORM635_in_matched_by_advises_a_comparison(
        string parameter,
        string value,
        string advice
    )
    {
        var diagnostics = PartDiagnostics(
            $"mutation m({parameter}, id: Uuid, plus: Decimal) {{ update Mark m matched by m.team == {value}, m.id == id {{ m.amount += plus }} else insert {{ m.amount = plus }} }}"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM635 ");
        await Assert.That(diagnostics[0]).Contains(advice);
    }

    [Test]
    public async Task ORM635_of_a_binding_in_matched_by_advises_a_comparison()
    {
        var diagnostics = PartDiagnostics(
            "mutation m(first: Uuid, id: Uuid, plus: Decimal) { atomic { with made = (insert Pin p { p.id = first; p.amount = 0 } returning p.amount); update Mark m matched by m.team == made, m.id == id { m.amount += plus } else insert { m.amount = plus } } }"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM635 ");
        await Assert.That(diagnostics[0]).Contains("'m.team.id == made'");
    }

    [Test]
    public async Task ORM635_in_the_block_of_an_update_with_matched_by_advises_an_assignment()
    {
        var diagnostics = PartDiagnostics(
            "mutation m(id: Uuid, team: Uuid) { update Pin p matched by p.id == id { p.team = team } else insert same { p.amount = 0 } }"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains("'p.team.id = team'");
    }

    [Test]
    public async Task ORM636_in_matched_by_advises_a_comparison()
    {
        var diagnostics = PartDiagnostics(
            "mutation m(id: Int, player: Player) { update Locker l matched by l.player == player { l.amount += 1 } else insert { l.id = id; l.amount = 1 } }"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM636 ");
        await Assert.That(diagnostics[0]).Contains("'l.player.zone == …', 'l.player.id == …'");
    }

    [Test]
    public async Task The_parts_that_a_key_leaves_out_are_assigned_in_else_insert()
    {
        const string Unit =
            "mutation m(id: Int, zone: Int, number: Int) { update Gate g matched by g.seat.zone == zone { g.amount += 1 } else insert { g.id = id; g.seat.number = number; g.amount = 1 } }";

        await Assert.That(PartDiagnostics(Unit)).IsEmpty();

        await Assert
            .That(string.Join('\n', RunRaw(PartSchema + Unit).GeneratedTrees))
            .Contains("ON CONFLICT (\"seat_zone\") DO UPDATE SET \"amount\" = ");
    }

    [Test]
    [Arguments("t.seat.zone == zone", "ORM090,ORM636")]
    [Arguments("t.seat.zone == zone, t.seat.zone == zone", "ORM090,ORM028,ORM636")]
    [Arguments("t.seat.row == zone, t.seat.number == zone", "ORM636,ORM090")]
    [Arguments("t.amount.zone == zone", "ORM636,ORM090,ORM026")]
    public async Task Parts_that_are_no_key_are_refused_in_matched_by_of_an_update(
        string key,
        string codes
    )
    {
        var diagnostics = PartDiagnostics(
            $"mutation m(zone: Int) {{ update Tally t matched by {key} {{ t.amount += 1 }} else insert {{ t.id = 1; t.amount = 1 }} }}"
        );

        await Assert.That(string.Join(",", diagnostics.Select(x => x[..6]))).IsEqualTo(codes);
    }

    [Test]
    public async Task A_part_that_may_be_missing_in_matched_by_of_an_update_is_ORM590()
    {
        var diagnostics = PartDiagnostics(
            "mutation m(id: Uuid, team: Uuid?) { update Pin p matched by p.team.id == team { p.amount += 1 } else insert { p.id = id; p.amount = 1 } }"
        );

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM590 ");
        await Assert.That(diagnostics[0]).Contains("'team.id' may be missing");
    }

    private static string[] PartDiagnostics(string unit) =>
        [
            .. RunRaw(PartSchema + unit)
                .Diagnostics.Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}"),
        ];

    private static string[] Diagnostics(string unit) =>
        [
            .. Driver(unit)
                .Diagnostics.Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}"),
        ];

    private static string Generated(string unit) => Driver(unit).WithSql(".commands.g.cs");

    private static GeneratorDriverRunResult Driver(string unit) => RunRaw($"{Schema}\n{unit}");

    private static GeneratorDriverRunResult RunRaw(string source) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/shop.goql", source))
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult();
}
