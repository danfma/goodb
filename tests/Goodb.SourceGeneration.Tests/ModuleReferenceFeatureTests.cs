using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>049 beside the features that landed after it was written: a name of another module in each of them.</summary>
public sealed class ModuleReferenceFeatureTests
{
    private const string Platform = """
        module platform

        scalar Email extending String @csharp("Domain.Email", converter: "App.EmailConverter")
        scalar UserId extending Long @csharp("Domain.UserId", converter: "App.UserIdConverter")
        scalar TenantId extending Uuid @csharp("Domain.TenantId", converter: "App.TenantIdConverter")
        scalar Code36 extending String @postgres::column_type("varchar(36)")
        scalar Code extending String
        alias Day = Date

        entity User { id: UserId @primary @generated; name: String; email: Email @unique }
        entity Label { code: Code36 @primary; locale: String; content: Bytes }
        """;

    // 045: a parameter and a session value typed by a scalar of another module, however it is written.
    [Test]
    [Arguments("platform.Email", "global::Domain.Email")]
    [Arguments("Email", "global::Domain.Email")]
    [Arguments("Mail", "global::Domain.Email")]
    [Arguments("List<platform.Email>", "IReadOnlyList<global::Domain.Email>")]
    [Arguments("platform.UserId", "global::Domain.UserId")]
    [Arguments("platform.Code", "string")]
    [Arguments("platform.Day", "global::System.DateOnly")]
    public async Task A_parameter_is_typed_by_a_scalar_or_an_alias_of_another_module(
        string type,
        string clr
    )
    {
        var files = new[]
        {
            Platform,
            "module app\nalias Mail = platform.Email\nentity Seat { id: Int @primary }\n"
                + $"query q(x: {type}) {{ from s in Seat select s }}",
        };

        await Assert.That(Problems(files)).IsEmpty();
        await Assert.That(Generated(files)).Contains($"{clr} x");
    }

    [Test]
    public async Task A_session_value_is_typed_by_a_scalar_of_another_module()
    {
        var files = new[]
        {
            Platform,
            "module app\nsession tenant: platform.TenantId\n"
                + ""
                + "entity Seat { id: Int @primary; tenant_id: platform.TenantId; rules { postgres::policy(tenant_id == session.tenant) } }",
        };

        await Assert.That(Problems(files)).IsEmpty();
        await Assert.That(Generated(files)).Contains("global::Domain.TenantId Tenant");
    }

    [Test]
    [Arguments("query q(x: Email) { from s in Seat select s }")]
    [Arguments("query q(x: List<Email>) { from s in Seat select s }")]
    [Arguments("session tenant: Email")]
    public async Task A_scalar_of_two_other_modules_is_told_where_it_types_a_value(string written)
    {
        var problems = Problems(
            Platform,
            "module other; scalar Email extending String",
            "module app\nentity Seat { id: Int @primary }\n" + written
        );

        await Assert.That(problems.Select(x => x.Id)).IsEquivalentTo(["ORM043"]);
        await Assert
            .That(problems[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("(other, platform)");
    }

    // A refused scalar is nothing, in its own module and in another.
    [Test]
    public async Task A_scalar_with_the_name_of_a_type_of_the_language_takes_no_member_of_another_file()
    {
        var problems = Problems(
            "module app\nscalar Int extending String",
            "module app\nentity Seat { id: Int @primary }\n"
                + "query q(id: Int) { from s in Seat where s.id == id select s }"
        );

        await Assert.That(problems.Select(x => x.Id)).IsEquivalentTo(["ORM323"]);
    }

    // 042: the signature of a function, as its call.
    [Test]
    public async Task A_function_takes_and_gives_an_alias_of_another_module()
    {
        var files = new[]
        {
            Platform,
            "module app\nfunction next(on: platform.Day): platform.Day = \"public.next\"\n"
                + "entity Seat { id: Int @primary; on: platform.Day }\n"
                + "query q(d: platform.Day) { from s in Seat where next(s.on) == d select s }",
        };

        await Assert.That(Problems(files)).IsEmpty();
    }

    // 044: the key of the other module gives its type to the column that refers to it.
    [Test]
    public async Task A_reference_to_a_key_of_a_column_type_of_another_module_has_that_type()
    {
        var files = new[]
        {
            Platform,
            "module app\nentity Seat { id: Int @primary; tag: platform.Label?; own: platform.Code36 }\n"
                + "query q(c: platform.Code36) { from s in Seat where s.tag.code == c && s.own == c select s }",
        };

        await Assert.That(Problems(files)).IsEmpty();

        var generated = Generated(files);

        await Assert.That(generated).Contains("\"own\" varchar(36) NOT NULL");
        await Assert.That(generated).Contains("\"tag_id\" varchar(36)");
        await Assert
            .That(generated)
            .Contains("\"s\".\"tag_id\" = $1::varchar AND \"s\".\"own\" = $1::varchar")
            .And.DoesNotContain("JOIN");
    }

    // 047 and 054: the values that an entity of another module holds, and one item of a map of its entities.
    [Test]
    [Arguments("platform.Label")]
    [Arguments("Label")]
    public async Task A_collection_reads_from_an_entity_of_another_module(string from)
    {
        var files = new[]
        {
            "module platform\nentity Label { code: Int @primary; locale: String; content: Bytes; page: app.Page }",
            $"module app\nentity Page {{ id: Int @primary; locales: Set<String>(from: {from}, value: locale); "
                + "labels: Map<Int, platform.Label>(key: code) }\n"
                + "query q(k: Int) { from p in Page select { p.id; p.locales; one = p.labels[k] { code; content } } }",
        };

        await Assert.That(Problems(files)).IsEmpty();
        await Assert.That(Generated(files)).Contains("\"platform\".\"label\"");
    }

    // 041: a template of another module reads the session of the module of the entity that extends it.
    [Test]
    public async Task An_inherited_policy_reads_the_session_of_the_module_that_extends()
    {
        const string template = """
            module platform
            session tenant_id: Uuid

            abstract entity Isolated { tenant_id: Uuid @default(session.tenant_id); rules { postgres::policy(tenant_id == session.tenant_id) } }
            """;

        const string extends =
            "entity Note extending platform.Isolated { id: Int @primary }\n"
            + "query q() { from n in Note select n }";

        var files = new[] { template, "module app\nsession tenant_id: Uuid\n" + extends };

        await Assert.That(Problems(files)).IsEmpty();
        await Assert.That(Generated(files)).Contains("record AppSessionValues");

        await Assert
            .That(Problems(template, "module app\n" + extends).Select(x => x.Id).Distinct())
            .IsEquivalentTo(["ORM356"]);
    }

    // #417: the base is right, so the module that lacks the value is named, and the place is where the base is extended.
    [Test]
    [Arguments(
        "trait Isolated { tenant_id: Uuid; rules { postgres::policy(tenant_id == session.tenant_id) } }"
    )]
    [Arguments("trait Isolated { tenant_id: Uuid @default(session.tenant_id) }")]
    [Arguments("abstract entity Isolated { tenant_id: Uuid @default(session.tenant_id) }")]
    [Arguments(
        "trait Held { tenant_id: Uuid @default(session.tenant_id) }\ntrait Isolated extending Held { }"
    )]
    public async Task A_session_value_that_a_module_lacks_is_told_where_it_extends_the_base(
        string isolated
    )
    {
        var told = Problems(
            "module platform\nsession tenant_id: Uuid\n" + isolated,
            "module app\nentity Plain { id: Int @primary }\n"
                + "entity Note extending platform.Isolated { id: Int @primary }\n"
                + "entity Task extending\n  platform.Isolated { id: Int @primary }"
        );

        await Assert
            .That(told.Select(x => x.GetMessage(CultureInfo.InvariantCulture)).Distinct())
            .IsEquivalentTo(["'session.tenant_id' is not a session value of module 'app'"]);

        await Assert
            .That(
                told.Select(x => x.Location.GetLineSpan())
                    .Select(x => (x.Path, x.StartLinePosition))
            )
            .IsEquivalentTo([
                ("schema/app1.goql", new LinePosition(2, 22)),
                ("schema/app1.goql", new LinePosition(4, 2)),
            ]);
    }

    // A template of the module itself that extends the other one is what lacks the value, and is told once.
    [Test]
    public async Task A_template_between_the_two_modules_is_what_lacks_the_session_value()
    {
        var told = Problems(
            "module platform\nsession tenant_id: Uuid\ntrait Isolated { tenant_id: Uuid @default(session.tenant_id) }",
            "module app\nabstract entity Held extending platform.Isolated { id: Int @primary }\n"
                + "entity Note extending Held { }\nentity Task extending Held { }"
        );

        await Assert.That(told.Select(x => x.Id)).IsEquivalentTo(["ORM356"]);

        await Assert
            .That(told.Single().Location.GetLineSpan().StartLinePosition)
            .IsEqualTo(new LinePosition(1, 31));
    }

    // The module of the base lacks it too, so the base is wrong where it is written.
    [Test]
    public async Task A_base_that_reads_a_value_of_no_module_is_told_where_it_is_written()
    {
        var told = Problems(
            "module app\ntrait Isolated { tenant_id: Uuid @default(session.tenant_id) }",
            "module app\nentity Note extending Isolated { id: Int @primary }"
        );

        await Assert
            .That(told.Select(x => x.Location.GetLineSpan().Path).Distinct())
            .IsEquivalentTo(["schema/app0.goql"]);

        await Assert
            .That(told[0].GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo("'session.tenant_id' is not a session value of module 'app'");
    }

    [Test]
    [Arguments(
        "external entity Op { id: Int @primary; tenant_id: Uuid; rules { postgres::policy(tenant_id == session.tenant_id) } }"
    )]
    [Arguments("external entity Op extending platform.Isolated { id: Int @primary }")]
    public async Task An_external_entity_takes_no_policy(string declaration)
    {
        var problems = Problems(
            "module platform\nsession tenant_id: Uuid\n"
                + ""
                + "abstract entity Isolated { tenant_id: Uuid; rules { postgres::policy(tenant_id == session.tenant_id) } }",
            "module app\nsession tenant_id: Uuid\n" + declaration
        );

        await Assert.That(problems.Select(x => x.Id)).IsEquivalentTo(["ORM433"]);
    }

    // 041 and 062: the tenant of a key that refers into another module, and the session fills it on an external entity.
    [Test]
    public async Task A_typed_tenant_in_a_key_crosses_modules()
    {
        var files = new[]
        {
            "module platform\nsession tenant_id: Uuid\n"
                + "entity Pupil { tenant_id: Uuid @default(session.tenant_id); id: Int @primary; rules { unique(tenant_id, id) } }\n"
                + "external entity Room { tenant_id: Uuid @default(session.tenant_id); id: Int @primary }",
            "module app\nsession tenant_id: Uuid\n"
                + ""
                + "entity Mark { tenant_id: Uuid @default(session.tenant_id); id: Int; pupil: platform.Pupil by (tenant_id shared, id); rules { primary(tenant_id, id) } }\n"
                + "mutation add(id: Int) { insert platform.Room r { r.id = id } }",
        };

        await Assert.That(Problems(files)).IsEmpty();
    }

    // 059, 052, 061: a lock on a row of another module, a null to a reference into it, and a check in SQL that nothing
    // compares on a table of another project.
    [Test]
    public async Task A_lock_a_null_and_a_check_in_sql_meet_an_external_entity()
    {
        var files = new[]
        {
            "module platform\n"
                + "external entity Op { id: Int @primary; name: String; rules { check(\"length(name) > 0\", language: \"sql\", name: \"op_name\") } }",
            "module app\nentity Task { id: Int @primary; op: platform.Op? }\n"
                + "query held() { from o in platform.Op lock o to delete skip locked select o }\n"
                + "query joined() { from t in Task join o in platform.Op on o.id == t.op.id lock t to read lock o to read select t }\n"
                + "mutation let_go(id: Int) { update Task t where t.id == id set { t.op = null } }",
        };

        await Assert.That(Problems(files)).IsEmpty();
    }

    // A name that the unit introduced is that, whatever module has the same one.
    [Test]
    [Arguments("from p in Page let lines = p.parts; select { n = count(lines) }")]
    [Arguments("from p in Page select { n = sum(from lines in p.parts select lines.total) }")]
    [Arguments(
        "from p in Page where any(from lines in p.parts where contains(lines.name, \"a\")) select p"
    )]
    public async Task A_let_or_a_lambda_parameter_may_have_the_name_of_a_module(string body)
    {
        const string app =
            "module app\nentity Page { id: Int @primary; parts: Set<Part> }\n"
            + "entity Part { id: Int @primary; page: Page; name: String; total: Int }\n";

        await Assert
            .That(
                Problems(
                    "module lines\nentity Ignored { id: Int @primary }",
                    app,
                    "module app\nquery q() { " + body + " }"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task The_key_of_a_map_parameter_is_an_alias_of_another_module()
    {
        var files = new[]
        {
            Platform + "alias Key = String;",
            "module app\nentity Seat { id: Int @primary; tags: Map<String, Int> }\n"
                + "mutation m(x: Map<platform.Key, Int>) { update Seat s where s.id == 1 set { s.tags = x } }",
        };

        await Assert.That(Problems(files)).IsEmpty();
        await Assert.That(Generated(files)).Contains("IReadOnlyDictionary<string, int> x");
    }

    [Test]
    [Arguments("query q(x: Day) { from s in Seat select s }")]
    [Arguments("query q(x: List<Day>) { from s in Seat select s }")]
    [Arguments("query q(x: Set<Day>) { from s in Seat select s }")]
    [Arguments("query q(x: Map<Day, Int>) { from s in Seat select s }")]
    [Arguments("query q(x: Map<String, Day>) { from s in Seat select s }")]
    [Arguments("session day: Day")]
    [Arguments("function next(on: Day): Int = \"public.next\"")]
    [Arguments("function next(): Day = \"public.next\"")]
    [Arguments("function next(on: List<Day>): Int = \"public.next\"")]
    [Arguments("function next(on: Set<Day>): Int = \"public.next\"")]
    [Arguments("function next(on: Map<Day, Int>): Int = \"public.next\"")]
    [Arguments("function next(on: Map<String, Day>): Int = \"public.next\"")]
    public async Task An_alias_of_two_other_modules_is_told_where_it_types_a_value(string written)
    {
        var problems = Problems(
            "module platform; alias Day = Date",
            "module other; scalar Day extending String",
            "module app\nentity Seat { id: Int @primary }\n" + written
        );

        await Assert.That(problems.Select(x => x.Id).Distinct()).IsEquivalentTo(["ORM043"]);
        await Assert
            .That(problems[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("(other, platform)");
    }

    [Test]
    public async Task An_ambiguous_type_of_a_parameter_is_told_at_the_type()
    {
        var problem = Problems(
                "module platform; alias Day = Date",
                "module other; alias Day = Date",
                "module app\nentity Seat { id: Int @primary }\nquery q(x: Day) { from s in Seat select s }"
            )
            .Single();

        var start = problem.Location.GetLineSpan().StartLinePosition;

        await Assert.That((start.Line, start.Character)).IsEqualTo((2, 11));
    }

    // 072: the function of a default is the one of the module where the default is written.
    [Test]
    [Arguments("trait Dated { at: Date @default(today()) }")]
    [Arguments("abstract entity Dated { at: Date @default(today()) }")]
    [Arguments("trait Stamped { at: Date @default(today()) }\ntrait Dated extending Stamped { }")]
    public async Task An_inherited_default_calls_the_function_of_the_module_that_writes_it(
        string declaration
    )
    {
        const string entity =
            "entity Seat extending platform.Dated { id: Int @primary }\n"
            + "mutation m() { insert Seat s { s.id = 1 } }";

        var platform = "module platform\nfunction today(): Date = \"public.today\"\n" + declaration;

        await Assert.That(Problems(platform, "module app\n" + entity)).IsEmpty();
        await Assert
            .That(Generated(platform, "module app\n" + entity))
            .Contains("\"public\".\"today\"()");

        // One of the same name in the module that extends changes nothing.
        var other = "module app\nfunction today(): Date = \"public.other\"\n" + entity;
        var generated = Generated(platform, other);

        await Assert.That(generated).Contains("\"public\".\"today\"()");
        await Assert.That(generated).DoesNotContain("\"public\".\"other\"");
    }

    [Test]
    public async Task A_default_through_two_modules_calls_the_function_of_the_first()
    {
        var files = new[]
        {
            "module platform\nfunction today(): Date = \"public.today\"\n"
                + "trait Dated { at: Date @default(today()) }",
            "module shared\nabstract entity Kept extending platform.Dated { }",
            "module app\nentity Seat extending shared.Kept { id: Int @primary }\n"
                + "mutation m() { insert Seat s { s.id = 1 } }",
        };

        await Assert.That(Problems(files)).IsEmpty();
        await Assert.That(Generated(files)).Contains("\"public\".\"today\"()");
    }

    [Test]
    public async Task A_default_names_a_function_of_another_module()
    {
        var files = new[]
        {
            "module platform\nfunction today(): Date = \"public.today\"",
            "module app\nentity Seat { id: Int @primary; at: Date @default(platform.today()) }\n"
                + "mutation m() { insert Seat s { s.id = 1 } }",
        };

        await Assert.That(Problems(files)).IsEmpty();
        await Assert.That(Generated(files)).Contains("\"public\".\"today\"()");
        await Assert.That(Generated(files)).Contains("DEFAULT \"public\".\"today\"()");
    }

    // Told of the trait in its file and of the entity in its own, both times with the name as it is written.
    [Test]
    [Arguments("nothing()", "'nothing' is not declared as a function of module 'platform'")]
    [Arguments("platform.now()", "'now' does not exist; the clock is 'std.now()'")]
    public async Task What_an_inherited_default_cannot_call_is_told_as_it_is_written(
        string call,
        string expected
    )
    {
        var messages = Problems(
                $"module platform\ntrait Dated {{ at: DateTime @default({call}) }}",
                "module app\nentity Seat extending platform.Dated { id: Int @primary }"
            )
            .Select(x => x.GetMessage(CultureInfo.InvariantCulture))
            .ToList();

        await Assert.That(messages).Count().IsEqualTo(2);

        foreach (var message in messages)
        {
            await Assert.That(message).EndsWith(expected);
        }
    }

    [Test]
    [Arguments(
        "platform.tomorrow()",
        "'tomorrow' is not declared as a function of module 'platform'"
    )]
    [Arguments("platform.number()", "'number' gives a 'Int', and this is a 'Date'")]
    [Arguments(
        "platform::today()",
        "write 'platform.today(…)'; '::' is not written before the module of a function"
    )]
    [Arguments(
        "postgres::today()",
        "declare 'function today(…): … = postgres::\"today\"' in the module, and write 'today(…)'"
    )]
    [Arguments("today()", "'today' is not declared as a function of module 'app'")]
    public async Task What_a_default_cannot_call_of_another_module_is_refused(
        string call,
        string expected
    )
    {
        var refused = Problems(
                "module platform\nfunction today(): Date = \"public.today\"\n"
                    + "function number(): Int = \"public.number\"",
                $"module app\nentity Seat {{ id: Int @primary; at: Date @default({call}) }}"
            )
            .Single();

        await Assert.That(refused.Id).IsEqualTo("ORM156");
        await Assert.That(refused.GetMessage(CultureInfo.InvariantCulture)).EndsWith(expected);
    }

    [Test]
    public async Task An_insert_into_an_external_entity_calls_the_function_of_a_default()
    {
        var files = new[]
        {
            "module platform\nfunction today(): Date = \"public.today\"\n"
                + "external entity Operator { id: Int @primary; at: Date @default(today()) }",
            "module app\nmutation m() { insert platform.Operator o { o.id = 1 } }",
        };

        await Assert.That(Problems(files)).IsEmpty();
        await Assert.That(Generated(files)).Contains("\"public\".\"today\"()");
    }

    [Test]
    public async Task A_scalar_of_another_module_brings_its_range_of_length()
    {
        var files = new[]
        {
            "module platform\nscalar Name extending String @length(2, 80)",
            "module app\nentity Seat { id: Int @primary; name: platform.Name }",
        };

        await Assert.That(Problems(files)).IsEmpty();
        await Assert
            .That(Generated(files))
            .Contains("length(\"name\") >= 2 AND length(\"name\") <= 80");
    }

    // 065: a role is of the database, so an entity of another module says nothing about it.
    [Test]
    public async Task A_policy_of_a_role_meets_entities_of_other_modules()
    {
        const string external =
            ""
            + "external entity Operator { id: Int @primary; rules { postgres::policy(true, to: \"auditor\") } }";

        var refused = Problems("module platform\n" + external);

        await Assert.That(refused.Select(x => x.Id)).IsEquivalentTo(["ORM433"]);

        var files = new[]
        {
            Platform,
            "module app\nsession tenant: Uuid\n"
                + ""
                + ""
                + "entity Seat { id: Int @primary; tenant_id: Uuid; user: platform.User; rules { postgres::policy(tenant_id == session.tenant); postgres::policy(true, to: \"auditor\") } }\n"
                + "query q() { from s in Seat select { s.id; name = s.user.name } }",
        };

        await Assert.That(Problems(files)).IsEmpty();
        await Assert.That(Generated(files)).Contains("auditor");
    }

    // 110: the key of a map is unique by its columns, wherever the entity it refers to is declared.
    [Test]
    [Arguments(" rules { unique(owner, locale); }", 0)]
    [Arguments("", 1)]
    public async Task The_key_of_a_map_is_unique_with_an_owner_of_another_module(
        string rules,
        int problems
    )
    {
        var files = new[]
        {
            "module platform\nentity Label { id: Int @primary; texts: Map<String, app.Text>(key: locale) }",
            $"module app\nentity Text {{ id: Int @primary; owner: platform.Label; locale: String;{rules} }}",
        };

        await Assert.That(Problems(files)).Count().IsEqualTo(problems);
    }

    private static System.Collections.Immutable.ImmutableArray<Diagnostic> Problems(
        params string[] files
    ) => Run(files).Diagnostics;

    private static string Generated(params string[] files) =>
        string.Join("\n", Run(files).GeneratedTrees.Select(x => x.ToString()));

    private static GeneratorDriverRunResult Run(string[] files) =>
        GeneratorTestHarness
            .CreateDriver([
                .. files.Select((x, i) => new TestAdditionalText($"schema/app{i}.goql", x)),
            ])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
