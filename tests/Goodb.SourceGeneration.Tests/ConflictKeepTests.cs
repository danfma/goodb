using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 080 Part 2: <c>on conflict (…) keep</c> for plain inserts and list inserts.</summary>
public sealed class ConflictKeepTests
{
    private const string Schema = """
        module app;

        session tenant: Int;
        session clearance: Int;

        function next_uuid(): Uuid = postgres::"pg_catalog.gen_random_uuid";

        entity Tag {
          id: Uuid @primary;
          name: String @unique;
          note: String?;
          code: String? @unique;
          version: Int @concurrency;
        }

        entity LiveTag {
          id: Uuid @primary;
          code: String;
          active: Bool;

          rules {
            unique(code, where: active);
          }
        }

        entity Step {
          id: Long @primary @generated;
          label: String @unique;
        }

        entity Item {
          id: Uuid @primary;
          tag: Tag;
          label: String;
        }

        entity SecretTag {
          id: Int @primary;
          tenant_id: Int @default(session::tenant);
          name: String;
          level: Int;

          rules {
            postgres::policy(tenant_id == session::tenant);
            postgres::policy(level <= session::clearance);
            unique(tenant_id, name);
          }
        }

        entity CaseTag {
          id: Int @primary;
          code: String @unique @postgres::column_type("citext");
          label: String;
        }

        entity VolatileTag {
          id: Uuid @primary @default(next_uuid());
          label: String;
        }

        entity VolatileCodeTag {
          id: Int @primary;
          code: Uuid @unique @default(next_uuid());
          label: String;
        }

        entity LiteralTag {
          id: Int @primary;
          code: String @unique @default("default-code");
          label: String;
        }

        record NewTag { id: Uuid; name: String; note: String?; code: String?; }
        record NewLiveTag { id: Uuid; code: String; active: Bool; }
        record NewStep { label: String; }
        record NewCaseTag { id: Int; code: String; label: String; }
        record NewVolatileTag { label: String; }
        record NewVolatileCodeTag { id: Int; label: String; }
        record NewLiteralTag { id: Int; label: String; }
        """;

    [Test]
    public async Task Plain_and_list_keep_mutations_compile_cleanly()
    {
        const string Units = """
            mutation tag_named(id: Uuid, name: String) {
              insert Tag t matched by t.name { t.id = id t.name = name }
              else keep
              returning t
            }

            mutation tag_note(id: Uuid, name: String, note: String?) {
              insert Tag t matched by t.name { t.id = id t.name = name t.note = note }
              else keep
              returning t.note
            }

            mutation tag_by_optional_code(id: Uuid, name: String, code: String?) {
              insert Tag t matched by t.code { t.id = id t.name = name t.code = code }
              else keep
              returning t
            }

            mutation live_tag_keep(id: Uuid, code: String, active: Bool) {
              insert LiveTag t matched by t.code { t.id = id t.code = code t.active = active }
              else keep
              returning t
            }

            mutation ensure_tag_and_item(tag_id: Uuid, tag_name: String, item_id: Uuid, label: String) {
              with tag = (insert Tag t matched by t.name { t.id = tag_id t.name = tag_name } else keep)
              insert Item i { i.id = item_id i.tag = tag i.label = label }
            }

            mutation ensure_tag_atomic(id: Uuid, name: String) {
              atomic {
                insert Tag t matched by t.name { t.id = id t.name = name }
                else keep
                returning t
              }
            }

            mutation keep_tags(tags: List<NewTag>) {
              insert Tag t from row in tags matched by t.name { t.id = row.id t.name = row.name t.note = row.note }
              else keep
              returning t
            }

            mutation keep_tags_ordered(tags: List<NewTag>) {
              insert Tag t from row in tags matched by t.name { t.id = row.id t.name = row.name }
              else keep
              returning t
              order by row
            }

            mutation keep_tags_fixed_name(name: String, tags: List<NewTag>) {
              insert Tag t from row in tags matched by t.name { t.id = row.id t.name = name }
              else keep
              returning t
              order by row
            }

            mutation keep_case_tags(tags: List<NewCaseTag>) {
              insert CaseTag t from row in tags matched by t.code { t.id = row.id t.code = row.code t.label = row.label }
              else keep
              returning t
              order by row
            }

            mutation keep_secret(id: Int, name: String, level: Int) {
              insert SecretTag t matched by t.tenant_id, t.name { t.id = id t.name = name t.level = level }
              else keep
              returning t
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Units)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, Units)).IsEmpty();

        var generated = Filled.Generated(Schema, Units);

        await Assert.That(generated).Contains("DO NOTHING");
        await Assert.That(generated).DoesNotContain("DO UPDATE");
        await Assert.That(generated).DoesNotContain("UNION ALL");
        await Assert.That(generated).Contains(".AddRows<");
    }

    [Test]
    public async Task ORM590_refuses_keep_without_matched_by()
    {
        const string Plain = """
            mutation tag_named(id: Uuid, name: String) {
              insert Tag t { t.id = id t.name = name }
              else keep
              returning t
            }
            """;

        const string List = """
            mutation keep_tags(tags: List<NewTag>) {
              insert Tag t from row in tags { t.id = row.id t.name = row.name }
              else keep
              returning t
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Plain).Select(CodeOf)).Contains("ORM590");
        await Assert.That(Filled.Diagnostics(Schema, List).Select(CodeOf)).Contains("ORM590");
    }

    [Test]
    public async Task ORM581_refuses_keep_without_returning_outside_with_binding()
    {
        const string Plain = """
            mutation tag_named(id: Uuid, name: String) {
              insert Tag t matched by t.name { t.id = id t.name = name }
              else keep
            }
            """;

        const string List = """
            mutation keep_tags(tags: List<NewTag>) {
              insert Tag t from row in tags matched by t.name { t.id = row.id t.name = row.name }
              else keep
            }
            """;

        const string UnboundPreceding = """
            mutation two(id: Uuid, name: String, label: String) {
              insert Tag t matched by t.name { t.id = id t.name = name }
              else keep
              insert Step s { s.label = label }
            }
            """;

        const string UnboundPrecedingListWithReturning = """
            mutation two_list(tags: List<NewTag>, label: String) {
              insert Tag t from row in tags matched by t.name { t.id = row.id t.name = row.name }
              else keep
              returning t
              insert Step s { s.label = label }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Plain).Select(CodeOf)).Contains("ORM581");
        await Assert.That(Filled.Diagnostics(Schema, List).Select(CodeOf)).Contains("ORM581");
        await Assert
            .That(Filled.Diagnostics(Schema, UnboundPreceding).Select(CodeOf))
            .Contains("ORM581");
        await Assert
            .That(Filled.Diagnostics(Schema, UnboundPrecedingListWithReturning).Select(CodeOf))
            .Contains("ORM581");
    }

    [Test]
    public async Task ORM092_stays_for_ignore_in_with_binding()
    {
        const string Unit = """
            mutation bind_ignore(tag_id: Uuid, name: String, item_id: Uuid) {
              with tag = (insert Tag t matched by t.name { t.id = tag_id t.name = name } else discard)
              insert Item i { i.id = item_id i.tag = tag i.label = name }
            }
            """;

        await Assert.That(Filled.Diagnostics(Schema, Unit).Select(CodeOf)).Contains("ORM092");
    }

    [Test]
    public async Task ORM582_refuses_list_keep_over_optional_target_or_partial_index()
    {
        const string OptionalTarget = """
            mutation keep_tags(tags: List<NewTag>) {
              insert Tag t from row in tags matched by t.code { t.id = row.id t.name = row.name t.code = row.code }
              else keep
              returning t
            }
            """;

        const string PartialIndexTarget = """
            mutation keep_live(tags: List<NewLiveTag>) {
              insert LiveTag t from row in tags matched by t.code { t.id = row.id t.code = row.code t.active = row.active }
              else keep
              returning t
            }
            """;

        await Assert
            .That(Filled.Diagnostics(Schema, OptionalTarget).Select(CodeOf))
            .Contains("ORM582");
        await Assert
            .That(Filled.Diagnostics(Schema, PartialIndexTarget).Select(CodeOf))
            .Contains("ORM582");
    }

    [Test]
    public async Task Keep_refuses_omitted_function_default_target_but_allows_literal_and_session_defaults()
    {
        const string VolatilePlain = """
            mutation keep_volatile(label: String) {
              insert VolatileTag v matched by v.id { v.label = label }
              else keep
              returning v
            }
            """;

        const string VolatileList = """
            mutation keep_volatiles(items: List<NewVolatileTag>) {
              insert VolatileTag v from row in items matched by v.id { v.label = row.label }
              else keep
              returning v
            }
            """;

        const string VolatileSecondaryList = """
            mutation keep_volatile_codes(items: List<NewVolatileCodeTag>) {
              insert VolatileCodeTag v from row in items matched by v.code { v.id = row.id v.label = row.label }
              else keep
              returning v
            }
            """;

        const string GeneratedTarget = """
            mutation keep_step_by_id(label: String) {
              insert Step s matched by s.id { s.label = label }
              else keep
              returning s
            }
            """;

        const string LiteralList = """
            mutation keep_literals(items: List<NewLiteralTag>) {
              insert LiteralTag t from row in items matched by t.code { t.id = row.id t.label = row.label }
              else keep
              returning t
            }
            """;

        // Single-PK '@default(f())' and '@generated' are reported once by FilledMemberValidator without duplicate ORM093.
        await Assert
            .That(Filled.Diagnostics(Schema, VolatilePlain).Select(CodeOf).ToList())
            .IsEquivalentTo(["ORM526"]);
        await Assert
            .That(Filled.Diagnostics(Schema, VolatileList).Select(CodeOf).ToList())
            .IsEquivalentTo(["ORM526"]);
        await Assert
            .That(Filled.Diagnostics(Schema, GeneratedTarget).Select(CodeOf).ToList())
            .IsEquivalentTo(["ORM160"]);
        await Assert
            .That(Filled.Diagnostics(Schema, VolatileSecondaryList).Select(CodeOf))
            .Contains("ORM093");
        await Assert.That(Filled.Diagnostics(Schema, LiteralList)).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema, LiteralList)).IsEmpty();
    }

    [Test]
    public async Task Keep_does_not_claim_to_increment_version_in_documentation()
    {
        var doc = Documentation(
            "mutation tag_named(id: Uuid, name: String) { insert Tag t matched by t.name { t.id = id t.name = name } else keep returning t }"
        );

        await Assert.That(doc).Contains("<c>version</c> = 0");
        await Assert.That(doc).DoesNotContain("incremented");
    }

    private static string CodeOf(string diagnostic) => diagnostic.Split(' ', 2)[0];

    private static string Documentation(string unit)
    {
        var lines = Filled.Generated(Schema, unit).Split('\n').Select(x => x.Trim()).ToList();
        var method = lines.FindIndex(x => x.StartsWith("public async ", StringComparison.Ordinal));

        return lines[method - 1].StartsWith("///", StringComparison.Ordinal)
            ? lines[method - 1]
            : string.Empty;
    }
}
