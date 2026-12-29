using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A scalar with <c>@csharp</c> has the type of the user wherever the generated C# had that of its base (045).</summary>
public sealed class CSharpTypeTests
{
    private const string Email = "@csharp(\"Domain.Email\", converter: \"App.EmailConverter\")";
    private const string WallClock = "global::Goodb.Abstractions.Mapping.WallClockDateTime";

    private const string Schema = """
        module app;

        scalar Email extending String @csharp("Domain.Email", converter: "App.EmailConverter");
        scalar Code extending String @max_length(3) @csharp("Domain.Code");
        scalar UserId extending Uuid @csharp("Domain.UserId", converter: "App.UserIdConverter");
        scalar Level extending Int @csharp("Domain.Level", converter: "App.LevelConverter");
        scalar Status extending String @one_of("open", "closed") @csharp("Domain.Status", converter: "App.StatusConverter");
        scalar Stamp extending DateTime @csharp("Domain.Stamp", converter: "App.StampConverter");
        scalar Local extending LocalDateTime @csharp("Domain.Local", converter: "App.LocalConverter");

        entity User {
          id: UserId @primary;
          email: Email @unique;
          code: Code?;
          level: Level?;
          status: Status;
          seen: Stamp?;
          wall: Local?;
          boss: User?;
          tickets: Set<Ticket>;
        }

        entity Ticket { code: Code; number: Int; owner: User; title: String; rules { primary(code, number); } }

        entity Note { id: Int @primary; ticket: Ticket; }
        """;

    private const string Units = """
        module app;

        stream query by_id(id: UserId) { from u in User where u.id == id select u }

        stream query by_email(email: Email) { from u in User where u.email == email select u }

        stream query by_optional(email: optional Email, level: optional Level, seen: optional Stamp, wall: optional Local) {
          from u in User
          where u.email == email when email
          where u.level == level when level
          where u.seen == seen when seen
          where u.wall == wall when wall
          order by u.email
          select u
        }

        stream query by_emails(emails: List<Email>, levels: List<Level>, walls: List<Local>) {
          from u in User
          where u.email in emails && u.level in levels && u.wall in walls
          select u
        }

        stream query pick() {
          from u in User
          select {
            u.id
            u.email
            u.code
            u.level
            fallback = u.code ?? "x"
            either = u.boss.email ?? u.email
            boss = u.boss.id
            upper = u.email.ToUpper()
          }
        }

        stream query shaped() {
          from u in User
          select u { email, level, boss: { email, code }, tickets: { code, number, title } }
        }

        stream query extremes() {
          from t in Ticket
          select {
            t.code
            top = max(from u in User select u.email)
            low = min(from u in User select u.level)
          }
        }

        stream query lets() {
          from u in User
          let mail = u.email
          select { mail = mail }
        }

        mutation add(id: UserId, email: Email, status: Status, code: Code, level: Level, seen: Stamp, wall: Local) {
          insert User u {
            u.id = id
            u.email = email
            u.status = status
            u.code = code
            u.level = level
            u.seen = seen
            u.wall = wall
          } returning u
        }

        mutation rename(id: UserId, email: Email) {
          update User u
          where u.id == id
          set { u.email = email }
          returning u.email
        }

        mutation add_ticket(owner: UserId, code: Code) {
          insert Ticket t { t.code = code t.number = 1 t.owner = owner t.title = "a" } returning t
        }

        mutation chain(id: UserId, email: Email, status: Status, code: Code) {
          with user = (insert User u { u.id = id u.email = email u.status = status } returning u.id)
          insert Ticket t { t.code = code t.number = 2 t.owner = user t.title = "b" } returning t
        }

        stream query notes(key: Ticket) { from n in Note where n.ticket == key select n }

        mutation add_note(id: Int, key: Ticket) { insert Note n { n.id = id n.ticket = key } returning n }
        """;

    private const string Domain = """
        #nullable enable
        namespace Domain
        {
            public sealed record Email(string Value);
            public readonly record struct UserId(System.Guid Value);
            public readonly record struct Level(int Value);
            public enum Status { Open, Closed }
            public readonly record struct Stamp(System.DateTime Value);
            public readonly record struct Local(System.DateTime Value);
            public readonly record struct Grade(short Value);
            public readonly record struct Slot(System.TimeOnly Value);
            public readonly record struct Ratio(double Value);

            public sealed record Code(string Value)
                : Goodb.Abstractions.Mapping.IDatabaseConverter<Code, string>
            {
                public static Code FromDatabase(string value) => new(value);
                public static string ToDatabase(Code value) => value.Value;
            }
        }
        namespace App
        {
            using Domain;
            using Goodb.Abstractions.Mapping;

            public sealed class EmailConverter : IDatabaseConverter<Email, string>
            {
                public static Email FromDatabase(string value) => new(value);
                public static string ToDatabase(Email value) => value.Value;
            }

            public sealed class UserIdConverter : IDatabaseConverter<UserId, System.Guid>
            {
                public static UserId FromDatabase(System.Guid value) => new(value);
                public static System.Guid ToDatabase(UserId value) => value.Value;
            }

            public sealed class LevelConverter : IDatabaseConverter<Level, int>
            {
                public static Level FromDatabase(int value) => new(value);
                public static int ToDatabase(Level value) => value.Value;
            }

            public sealed class GradeConverter : IDatabaseConverter<Grade, short>
            {
                public static Grade FromDatabase(short value) => new(value);
                public static short ToDatabase(Grade value) => value.Value;
            }

            public sealed class SlotConverter : IDatabaseConverter<Slot, System.TimeOnly>
            {
                public static Slot FromDatabase(System.TimeOnly value) => new(value);
                public static System.TimeOnly ToDatabase(Slot value) => value.Value;
            }

            public sealed class RatioConverter : IDatabaseConverter<Ratio, double>
            {
                public static Ratio FromDatabase(double value) => new(value);
                public static double ToDatabase(Ratio value) => value.Value;
            }

            public sealed class StatusConverter : IDatabaseConverter<Status, string>
            {
                public static Status FromDatabase(string value) => value == "open" ? Status.Open : Status.Closed;
                public static string ToDatabase(Status value) => value == Status.Open ? "open" : "closed";
            }

            public sealed class StampConverter : IDatabaseConverter<Stamp, System.DateTime>
            {
                public static Stamp FromDatabase(System.DateTime value) => new(value);
                public static System.DateTime ToDatabase(Stamp value) => value.Value;
            }

            public sealed class LocalConverter : IDatabaseConverter<Local, System.DateTime>
            {
                public static Local FromDatabase(System.DateTime value) => new(value);
                public static System.DateTime ToDatabase(Local value) => value.Value;
            }
        }
        """;

    private const string Use = """
        namespace Use
        {
            using Domain;
            using Schema.App;

            public static class Uses
            {
                public static async System.Threading.Tasks.Task All(Goodb.Abstractions.Sessions.ISession session)
                {
                    var id = new UserId(System.Guid.NewGuid());
                    User? user = null;

                    await foreach (var u in session.ById(id)) { user = u; }

                    Email email = user!.Email;
                    UserId key = user.Id;
                    UserId? boss = user.BossId;
                    Code? code = user.Code;
                    Level? level = user.Level;
                    Status status = user.Status;
                    Stamp? seen = user.Seen;

                    await foreach (var u in session.ByOptional(email: email, level: level)) { }
                    await foreach (var u in session.ByEmails([email], [new Level(1)], [new Local(default)])) { }

                    await foreach (var p in session.Pick())
                    {
                        Email mail = p.Email;
                        Code fallback = p.Fallback;
                        Email either = p.Either;
                        UserId? other = p.Boss;
                        string upper = p.Upper;
                        Code? optional = p.Code;
                    }

                    await foreach (var s in session.Shaped())
                    {
                        Email mail = s.Email;
                        Email? bossMail = s.Boss?.Email;
                        foreach (var t in s.Tickets) { Code c = t.Code; }
                    }

                    await foreach (var e in session.Extremes())
                    {
                        Code c = e.Code;
                        Email? top = e.Top;
                        Level? low = e.Low;
                    }

                    await foreach (var l in session.Lets()) { Email mail = l.Mail; }

                    User? added = await session.Add(id, email, Status.Open, new Code("a"), new Level(1), new Stamp(default), new Local(default));
                    Email renamed = (await session.Rename(id, email))!;
                    var ticket = await session.AddTicket(id, new Code("a"));
                    Code ticketCode = ticket.Code;
                    UserId ticketOwner = ticket.OwnerId;
                    var chain = await session.Chain(id, email, Status.Open, new Code("a"));
                    Code chained = chain.Code;
                    var key2 = new TicketKey(chained, 2);
                    await foreach (var n in session.Notes(key2)) { Code held = n.TicketCode; }
                    var note = await session.AddNote(1, key2);
                    Code noted = note.TicketCode;
                }
            }
        }
        """;

    [Test]
    public async Task Every_place_of_a_member_has_the_type_of_the_user_and_compiles()
    {
        var errors = GeneratedCodeCompilation.Errors(
            [
                new TestAdditionalText("schema/app0.goql", Schema),
                new TestAdditionalText("schema/app2.goql", Units),
            ],
            Domain + Use
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    // An optional key of several members, and values of the user that go into a collection of their base.
    private const string Corners = """
        module app;

        stream query maybe_notes(key: optional Ticket) { from n in Note where n.ticket == key when key select n }

        mutation retag(id: UserId, emails: List<Email>) {
          update User u where u.id == id set { u.tags = emails } returning u
        }

        mutation tag_more(id: UserId, emails: List<Email>) {
          update User u where u.id == id set { u.tags += emails } returning u
        }

        mutation untag(id: UserId, email: Email) {
          update User u where u.id == id set { u.tags -= email } returning u
        }

        mutation retouch(id: UserId, email: Email) {
          with same = (update User u where u.id == id set { u.email = email } returning u.id)
          delete User u where u.id == same
        }

        mutation move(from: UserId, to: UserId, email: Email) {
          with old = (update User u where u.id == from set { u.email = email } returning u.email)
          update User u where u.id == to set { u.tags += old } returning u
        }
        """;

    [Test]
    public async Task Optional_keys_and_collections_of_the_base_compile()
    {
        var errors = GeneratedCodeCompilation.Errors(
            [
                new TestAdditionalText(
                    "schema/app0.goql",
                    Schema.Replace("boss: User?;", "boss: User?; tags: List<String>;")
                ),
                new TestAdditionalText("schema/app2.goql", Corners),
            ],
            Domain
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    // One column would be read through either converter, which may make two values of it.
    [Test]
    public async Task Member_that_shares_a_column_has_the_converter_of_the_part()
    {
        var ids = Ids(
            """
            module app;

            scalar Owned extending Int @csharp("Domain.Tenant", converter: "App.OwnedConverter");
            scalar Held extending Int @csharp("Domain.Tenant", converter: "App.HeldConverter");

            entity Locker { tenant: Held; number: Int; rules { primary(tenant, number); } }

            entity Loan { id: Int @primary; tenant: Owned; locker: Locker by (tenant shared, number); }
            """
        );

        await Assert.That(ids).IsNotEmpty();
    }

    [Test]
    public async Task Converter_that_does_not_implement_the_interface_is_refused_by_the_compiler_naming_it()
    {
        var errors = GeneratedCodeCompilation.Errors(
            """
            module app;

            scalar Email extending String @csharp("Domain.Email", converter: "App.EmailConverter");

            entity User { id: Int @primary; email: Email; }
            """,
            """
            namespace Domain { public sealed record Email(string Value); }
            namespace App
            {
                public sealed class EmailConverter
                {
                    public static Domain.Email FromDatabase(string value) => new(value);
                    public static string ToDatabase(Domain.Email value) => value.Value;
                }
            }
            """
        );

        await Assert.That(errors.Select(x => x.Id).Distinct()).IsEquivalentTo(["CS0311"]);

        await Assert
            .That(errors[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture))
            .Contains("IDatabaseConverter<Domain.Email, string>");
    }

    [Test]
    [Arguments("@csharp(\"global::Domain.Email\")", "ORM395")]
    [Arguments("@csharp(\"Domain.class\")", "ORM395")]
    [Arguments("@csharp(\"Domain.Email?\")", "ORM395")]
    [Arguments("@csharp(\"Domain.Email\", converter: \"App.\")", "ORM395")]
    [Arguments("@csharp(\"\")", "ORM395")]
    [Arguments("@csharp", "ORM109")]
    [Arguments("@csharp(Domain)", "ORM109")]
    [Arguments("@csharp(\"A\", \"B\")", "ORM109")]
    [Arguments("@csharp(\"A\", name: \"B\")", "ORM109")]
    [Arguments("@postgres::csharp(\"A\")", "ORM381")]
    [Arguments("@csharp(\"A\") @csharp(\"B\")", "ORM107")]
    public async Task Annotation_that_says_no_type_is_refused(string annotation, string id)
    {
        var ids = Ids($"module app;\n\nscalar Email extending String {annotation};\n");

        await Assert.That(ids).Contains(id);
    }

    [Test]
    [Arguments("entity User { id: Int @primary; name: String @csharp(\"A\"); }")]
    [Arguments("@csharp(\"A\") entity User { id: Int @primary; }")]
    public async Task Annotation_goes_on_a_scalar_only(string declaration)
    {
        var ids = Ids("module app;\n\n" + declaration);

        await Assert.That(ids).Contains("ORM036");
    }

    [Test]
    [Arguments("entity User { id: Int @primary; mails: Set<Email>; }")]
    [Arguments("entity User { id: Int @primary; mails: List<Email>; }")]
    [Arguments("entity User { id: Int @primary; counts: Map<Email, Int>; }")]
    [Arguments("entity User { id: Int @primary; counts: Map<String, Email>; }")]
    [Arguments(
        "entity User { id: Int @primary; }\nstream query q(mails: Set<Email>) { from u in User select u }"
    )]
    public async Task Collection_of_values_of_a_type_of_the_user_is_refused(string declaration)
    {
        var ids = Ids(
            "module app;\n\nscalar Email extending String @csharp(\"Domain.Email\");\n\n"
                + declaration
        );

        await Assert.That(ids).Contains("ORM396");
    }

    [Test]
    public async Task Scalar_that_two_files_declare_differently_is_refused()
    {
        var ids = Ids(
            "module app;\nscalar Email extending String @csharp(\"A.Email\");",
            "module app;\nscalar Email extending String @csharp(\"B.Email\");"
        );

        await Assert.That(ids).Contains("ORM397");
    }

    [Test]
    [Arguments("String")]
    [Arguments("Uuid")]
    public async Task Key_of_a_type_of_the_user_over_no_integer_is_not_generated(string type)
    {
        var ids = Ids(
            $"module app;\nscalar Id extending {type} @csharp(\"A.Id\");\n"
                + "entity User { id: Id @primary @generated; }"
        );

        await Assert.That(ids).Contains("ORM155");
    }

    [Test]
    public async Task Parameter_of_a_type_of_the_user_after_take_is_refused()
    {
        var ids = Ids(
            """
            module app;
            scalar Size extending Int @csharp("A.Size");
            entity User { id: Int @primary; }
            stream query q(size: Size) { from u in User order by u.id take size select u }
            """
        );

        await Assert.That(ids).Contains("ORM398");
    }

    // Items of maps (047): whole, by a member and as a shape, of a row and inside a collection; and values that are read
    // from an entity, which are of the base that the collection is declared with.
    private const string MapSchema = """
        module app;

        scalar Email extending String @csharp("Domain.Email", converter: "App.EmailConverter");
        scalar Code extending String @csharp("Domain.Code");
        scalar UserId extending Uuid @csharp("Domain.UserId", converter: "App.UserIdConverter");
        scalar Level extending Int @csharp("Domain.Level", converter: "App.LevelConverter");

        entity User { id: UserId @primary; shops: Set<Shop>; }

        entity Shop {
          id: UserId @primary;
          owner: User;
          contacts: Map<Code, Contact>(key: code);
          levels: Map<String, Int>(from: Contact, key: code, value: level);
          emails: Set<String>(from: Contact, value: email);
        }

        entity Contact {
          id: UserId @primary;
          shop: Shop;
          code: Code;
          email: Email;
          level: Level;
          backup: Level?;
          boss: User?;

          rules {
            unique(shop, code);
          }
        }

        stream query items(code: Code) {
          from s in Shop
          let named = s.contacts[code]
          where s.contacts[code]?.email == "a" || s.levels[code] == 1
          select {
            whole = s.contacts[code]
            email = s.contacts[code]?.email
            level = named?.level
            shaped = named { id, email, level, backup, boss: { id } }
            value = s.levels[code]
          }
        }

        stream query within(code: Code) {
          from u in User
          select {
            u.id
            shops = (from s in u.shops select {
              s.id
              whole = s.contacts[code]
              shaped = s.contacts[code] { email, level, backup }
              level = s.contacts[code]?.level
            })
          }
        }

        stream query values(email: Email) {
          from s in Shop
          where s.emails.Contains(email)
          select s { id, contacts: { email }, levels, emails }
        }

        stream query summaries() {
          from s in Shop
          select { top = max(s.emails), high = max(from x in s.levels select x), typed = max(from x in s.contacts select x.level) }
        }
        """;

    private const string MapUse = """
        namespace Use
        {
            using Domain;
            using Schema.App;

            public static class Uses
            {
                public static async System.Threading.Tasks.Task All(Goodb.Abstractions.Sessions.ISession session)
                {
                    await foreach (var x in session.Items(new Code("a")))
                    {
                        UserId? shop = x.Whole?.ShopId;
                        UserId? boss = x.Whole?.BossId;
                        Email? email = x.Email;
                        Level? level = x.Level;
                        Level? shaped = x.Shaped?.Level;
                        int? value = x.Value;
                    }

                    await foreach (var x in session.Within(new Code("a")))
                    {
                        foreach (var s in x.Shops)
                        {
                            UserId? shop = s.Whole?.ShopId;
                            Email? email = s.Shaped?.Email;
                            Level? level = s.Level;
                        }
                    }

                    await foreach (var x in session.Values(new Email("a")))
                    {
                        System.Collections.Generic.IReadOnlyDictionary<string, int> levels = x.Levels;
                        System.Collections.Generic.IReadOnlySet<string> emails = x.Emails;
                        foreach (var (code, contact) in x.Contacts) { Code c = code; Email e = contact.Email; }
                    }

                    await foreach (var x in session.Summaries())
                    {
                        string? top = x.Top;
                        int? high = x.High;
                        Level? typed = x.Typed;
                    }
                }
            }
        }
        """;

    [Test]
    public async Task Items_of_maps_have_the_type_of_the_user_and_values_of_the_base_stay_of_it()
    {
        var errors = GeneratedCodeCompilation.Errors(MapSchema, Domain + MapUse);

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    [Test]
    [Arguments("Set<Email>(from: Contact, value: email)")]
    [Arguments("Map<Email, String>(from: Contact, key: email, value: name)")]
    public async Task Values_read_from_an_entity_are_not_declared_with_a_type_of_the_user(
        string type
    )
    {
        var ids = Ids(
            $$"""
            module app;
            scalar Email extending String @csharp("Domain.Email");
            entity Shop { id: Int @primary; read: {{type}}; }
            entity Contact { id: Int @primary; shop: Shop; email: Email; name: String; rules { unique(shop, email); } }
            """
        );

        await Assert.That(ids).Contains("ORM396");
    }

    // A session value is one of the scalar, as a parameter is: in its record, in a default, a policy and a unit.
    private const string SessionSchema = """
        module app;

        scalar UserId extending Uuid @csharp("Domain.UserId", converter: "App.UserIdConverter");
        scalar Stamp extending DateTime @csharp("Domain.Stamp", converter: "App.StampConverter");
        scalar Local extending LocalDateTime @csharp("Domain.Local", converter: "App.LocalConverter");
        alias Tenant = UserId;

        session tenant: Tenant;
        session since: Stamp;
        session wall: Local;
        session plain: Uuid;

        entity Note { id: Int @primary; tenant: UserId @default(session::tenant); text: String; rules { postgres::policy(tenant == session::tenant); } }

        stream query mine() {
          from n in Note
          where n.tenant == session::tenant && n.tenant != session::plain
          select { n.id, tenant = session::tenant, plain = session::plain, since = session::since }
        }

        function fold(id: Uuid): String = "public.fold";

        query folded(id: UserId) {
          select { given = fold(id), held = fold(session::tenant) }
        }

        mutation add(id: Int, text: String) { insert Note n { n.id = id n.text = text } returning n }
        """;

    private const string SessionUse = """
        namespace Use
        {
            using Domain;
            using Schema.App;

            public static class Uses
            {
                public static AppSessionValues Values(UserId tenant) =>
                    new()
                    {
                        Tenant = tenant,
                        Since = new Stamp(default),
                        Wall = new Local(default),
                        Plain = tenant.Value,
                    };

                public static async System.Threading.Tasks.Task All(Goodb.Abstractions.Sessions.ISession session)
                {
                    await foreach (var x in session.Mine())
                    {
                        UserId tenant = x.Tenant;
                        System.Guid plain = x.Plain;
                        Stamp since = x.Since;
                    }

                    string given = (await session.Folded(new UserId(default))).Given;

                    UserId held = (await session.Add(1, "a")).Tenant;
                }
            }
        }
        """;

    [Test]
    public async Task Session_value_of_the_scalar_has_the_type_of_the_user_and_the_setting_that_of_the_base()
    {
        var errors = GeneratedCodeCompilation.Errors(SessionSchema, Domain + SessionUse);
        var values = Generated(SessionSchema, "public sealed record AppSessionValues");

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();

        await Assert
            .That(values)
            .Contains("Of(\"app.tenant\", global::App.UserIdConverter.ToDatabase(Tenant))");

        await Assert
            .That(values)
            .Contains("Instant(\"app.since\", global::App.StampConverter.ToDatabase(Since))");
    }

    // The converter gives the value of the base, and the SQL casts it to the type of the column (044).
    private const string ColumnTypeSchema = """
        module app;

        scalar Email extending String @postgres::column_type("public.citext") @csharp("Domain.Email", converter: "App.EmailConverter");
        scalar UserId extending Uuid @csharp("Domain.UserId", converter: "App.UserIdConverter") @postgres::column_type("varchar(36)");

        entity User { id: UserId @primary; email: Email @unique; boss: User?; notes: Map<Int, Note>(key: number); }

        entity Note { id: UserId @primary; owner: User; number: Int; mail: Email; rules { unique(owner, number); } }

        stream query by_email(email: Email, ids: List<UserId>) {
          from u in User where u.email == email && u.id in ids select u
        }

        stream query first_notes() {
          from u in User
          let mail = u.email
          select { mail = mail, note = u.notes[1], top = max(from o in User select o.email) }
        }

        mutation add(id: UserId, email: Email, boss: UserId) {
          insert User u { u.id = id u.email = email u.boss = boss } returning u
        }
        """;

    [Test]
    public async Task Type_of_the_user_and_type_of_the_column_go_on_one_scalar()
    {
        var errors = GeneratedCodeCompilation.Errors(ColumnTypeSchema, Domain);
        var query = Generated(ColumnTypeSchema, " ByEmail(");
        var insert = Generated(ColumnTypeSchema, " Add(");
        var entity = Generated(ColumnTypeSchema, "partial class User");

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
        await Assert.That(query).Contains("= $1::public.citext");
        await Assert.That(query).Contains("(1, global::App.EmailConverter.ToDatabase(email))");
        await Assert.That(insert).Contains("$1::varchar");
        await Assert.That(insert).Contains("(1, global::App.UserIdConverter.ToDatabase(id))");
        await Assert.That(entity).Contains("required global::Domain.Email Email");
    }

    // The row that a binding returns is there, so the value it holds is null only where the member may be.
    [Test]
    [Arguments("status")]
    [Arguments("id")]
    [Arguments("level")]
    [Arguments("email")]
    [Arguments("code")]
    [Arguments("seen")]
    [Arguments("wall")]
    public async Task Value_that_an_update_returns_to_a_binding_compiles(string member)
    {
        var schema =
            Schema
            + $$"""

                mutation pass_on(from: UserId, to: UserId, email: Email) {
                  with old = (update User u where u.id == from set { u.email = email } returning u.{{member}})
                  update User u where u.id == to set { u.{{(
                    member == "id" ? "boss" : member
                )}} = old } returning u
                }
                """;

        var errors = GeneratedCodeCompilation.Errors(schema, Domain);

        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();
        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    // The reader of the base would read a value of a wider type, which it does not hold.
    [Test]
    public async Task Value_of_a_wider_type_than_the_base_is_of_that_type()
    {
        var errors = GeneratedCodeCompilation.Errors(
            """
            module app;

            scalar Grade extending Short @csharp("Domain.Grade", converter: "App.GradeConverter");
            scalar Level extending Int @csharp("Domain.Level", converter: "App.LevelConverter");

            entity Paper { id: Int @primary; grade: Grade?; level: Level?; }

            stream query graded() {
              from p in Paper
              let named = p.grade ?? 100000
              select {
                kept = p.grade ?? 1
                chosen = p.id > 1 ? p.grade : 1
                whole = p.grade ?? 100000
                either = p.id > 1 ? p.grade : 100000
                turned = p.id > 1 ? 100000 : p.grade
                named = named
                wide = p.level ?? 3000000000
                real = p.level ?? 1.5
              }
            }
            """,
            Domain
                + """
                namespace Use
                {
                    using Domain;
                    using Schema.App;

                    public static class Uses
                    {
                        public static async System.Threading.Tasks.Task All(Goodb.Abstractions.Sessions.ISession session)
                        {
                            await foreach (var x in session.Graded())
                            {
                                Grade kept = x.Kept;
                                Grade? chosen = x.Chosen;
                                int whole = x.Whole;
                                int? either = x.Either;
                                int? turned = x.Turned;
                                int named = x.Named;
                                long wide = x.Wide;
                                double real = (double)x.Real;
                            }
                        }
                    }
                }
                """
        );

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    // The comparison casts, negates or reads a member of what each of the two values is converted to.
    [Test]
    [Arguments("Slot", "Time")]
    [Arguments("Stamp", "DateTime")]
    [Arguments("Local", "LocalDateTime")]
    [Arguments("Ratio", "Double")]
    [Arguments("Level", "Int")]
    [Arguments("Email", "String")]
    public async Task Value_of_a_binding_that_shares_a_part_is_compared(string scalar, string type)
    {
        var schema = $$"""
            module app;

            scalar Part extending {{type}} @csharp("Domain.{{scalar}}", converter: "App.{{scalar}}Converter");

            entity Room { part: Part; number: Int; rules { primary(part, number); } }

            entity Booking { id: Int @primary; part: Part; room: Room? by (part shared, number); label: String?; }

            mutation book(id: Int, room: Room) {
              with old = (update Booking b where b.id == 0 set { b.label = "a" } returning b.part)
              insert Booking b { b.id = id b.part = old b.room = room } returning b
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(schema, Domain);

        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();
        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    // What the converter makes of a value is what a column would round (079).
    [Test]
    [Arguments("Money")]
    [Arguments("Money?")]
    public async Task Decimal_of_the_converter_is_held_to_the_digits_of_the_column(string type)
    {
        var schema = $$"""
            module app;

            scalar Money extending Decimal(7, 2) @csharp("Domain.Money", converter: "App.MoneyConverter");

            entity Line { id: Int @primary; price: {{type}}; }

            record NewLine { id: Int; price: {{type}}; }

            mutation add(id: Int, price: Money) { insert Line l { l.id = id l.price = price } }

            mutation add_one(line: NewLine) { insert Line l { l.id = line.id l.price = line.price } }

            mutation add_all(lines: List<NewLine>) {
              insert Line l from row in lines { l.id = row.id l.price = row.price }
            }
            """;

        const string money = """
            namespace Domain { public readonly record struct Money(decimal Value); }
            namespace App
            {
                public sealed class MoneyConverter
                    : Goodb.Abstractions.Mapping.IDatabaseConverter<Domain.Money, decimal>
                {
                    public static Domain.Money FromDatabase(decimal value) => new(value);
                    public static decimal ToDatabase(Domain.Money value) => value.Value;
                }
            }
            """;

        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();

        await Assert
            .That(GeneratedCodeCompilation.Errors(schema, money).Select(x => x.ToString()))
            .IsEmpty();

        await Assert
            .That(Generated(schema, "AddAll"))
            .Contains("_ = global::Goodb.Abstractions.Mapping.DecimalPlaces.Within(");
    }

    // A cast before it, or a member read after it, has to take the whole of it.
    [Test]
    public async Task Conversion_of_a_value_that_may_be_null_is_one_operand()
    {
        var generated = Filled.Generated(
            Schema,
            "stream query q(level: optional Level) { from u in User where u.level == level when level select u }"
        );

        await Assert
            .That(generated)
            .Contains(
                "(level switch { { } __present => global::App.LevelConverter.ToDatabase(__present), _ => (int?)null })"
            );
    }

    [Test]
    [Arguments("u.level.Length == 1", "not of a Level")]
    [Arguments("u.level == \"a\"", "is not a value of type Level")]
    [Arguments(
        "u.level == u.email",
        "a value of type Level cannot be compared with a value of type Email"
    )]
    public async Task Message_names_the_scalar_of_a_member(string condition, string expected)
    {
        var said = Filled.Diagnostics(
            Schema,
            $"stream query q() {{ from u in User where {condition} select u }}"
        );

        await Assert.That(said.Single()).Contains(expected);
    }

    // The key and the value of an entry are cast to the types of the map.
    [Test]
    [Arguments("u.meta[old] = \"ok\"")]
    [Arguments("u.meta[\"last\"] = old")]
    [Arguments("u.meta -= old")]
    public async Task Value_of_a_binding_goes_into_an_entry_of_a_map(string assignment)
    {
        var schema =
            Schema.Replace("boss: User?;", "boss: User?; meta: Map<String, String>;")
            + $$"""

                mutation note(from: UserId, to: UserId, code: Code) {
                  with old = (update User u where u.id == from set { u.code = code } returning u.email)
                  update User u where u.id == to set { {{assignment}} } returning u
                }
                """;

        var errors = GeneratedCodeCompilation.Errors(schema, Domain);

        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();
        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    // The parts of a key and the elements of a list are checked before the first statement runs, each once.
    [Test]
    public async Task Dates_that_are_converted_are_checked_once_before_the_first_statement()
    {
        const string schema = """
            module app;

            scalar Local extending LocalDateTime @csharp("Domain.Local", converter: "App.LocalConverter");

            entity Slot { at: Local; number: Int; rules { primary(at, number); } }

            entity Booking { id: Int @primary; slot: Slot; label: String?; }

            mutation book(id: Int, slot: Slot, walls: List<Local>) {
              with old = (update Booking b where b.slot.at in walls set { b.label = "a" })
              insert Booking b { b.id = id b.slot = slot } returning b
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(schema, Domain);
        var body = Generated(schema, " Book(");
        var guards = body[..body.IndexOf("PreparedStatement(", System.StringComparison.Ordinal)];

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();

        await Assert
            .That(guards)
            .Contains($"{WallClock}.From(global::App.LocalConverter.ToDatabase(slot.At));");

        await Assert.That(guards).Contains("a list holds no null");
        await Assert.That(body).DoesNotContain($"{WallClock}.From({WallClock}");
    }

    // What the parser refuses names no type: neither in the file that demands the converters, nor for the parameters of
    // another file, nor against a file that names one.
    [Test]
    [Arguments("String @csharp(Domain)", "ORM109")]
    [Arguments("String @csharp(\"Domain.Email\", converter: App)", "ORM109")]
    [Arguments("String @csharp(\"Domain.Email\", using: \"App.A\")", "ORM109")]
    [Arguments(
        "String @csharp(\"Domain.Email\", converter: \"App.A\", converter: \"App.B\")",
        "ORM109"
    )]
    [Arguments("String @csharp(\"Domain.Email\",)", "ORM109")]
    [Arguments("String @csharp(\"Domain.Email\" converter)", "ORM001")]
    [Arguments("String @csharp(\"Domain.class\")", "ORM395")]
    [Arguments("Missing @csharp(\"Domain.Email\")", "ORM033")]
    [Arguments("Tags @csharp(\"Domain.Email\")", "ORM033")]
    public async Task Declaration_that_is_refused_names_no_type(string declared, string id)
    {
        var refused =
            $"module app;\nalias Tags = List<String>;\nscalar Email extending {declared};";
        const string units = """
            module app;
            entity User { id: Int @primary; email: String; }
            stream query q(email: Email) { from u in User where u.email == email select u }
            stream query some(emails: List<Email>) { from u in User where u.email in emails select u }
            """;

        // Refused for a type that is taken (ORM396), and nothing where the declaration is.
        const string collections = """
            module app;
            stream query all(emails: Set<Email>, map: Map<Email, Int>) { from u in User select u }
            """;

        const string agreed = """
            module app;
            scalar Email extending String @csharp("Domain.Email", converter: "App.EmailConverter");
            """;

        var alone = Run(refused, units, collections);
        var beside = Run(refused, units, agreed);

        var written = string.Join('\n', alone.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(alone.Diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
        await Assert.That(written).DoesNotContain("Demand<").And.DoesNotContain("global::Domain");
        await Assert.That(beside.Diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    // The old place is said once, and what is written there is read all the same (038), first in the file or not.
    [Test]
    [Arguments("module app;\n", $"{Email} scalar Email extending String;")]
    [Arguments("module app;\n", $"scalar Email {Email} extending String;")]
    [Arguments("", $"{Email} scalar Email extending String;")]
    [Arguments("", $"scalar Email {Email} extending String;")]
    public async Task Annotation_in_another_place_is_the_only_error(string module, string declared)
    {
        const string units = """
            entity User { id: Int @primary; email: String; }
            stream query q(email: Email) { from u in User where u.email == email select u }
            """;

        const string agreed = $"scalar Email extending String {Email};";

        string[] files = [module + declared, module + units, module + agreed];

        // A file without a module is told that it needs one, and is read all the same.
        await Assert.That(Ids(files).Count(x => x != "ORM095")).IsEqualTo(1);
    }

    // Without the ';' of the first scalar, what stands on the line after it belongs to the second.
    [Test]
    public async Task Annotation_of_the_next_scalar_is_not_of_the_one_before()
    {
        var ids = Ids(
            """
            module app;
            scalar Name extending String
            @csharp("Domain.Email") scalar Email extending String;
            """,
            """
            module app;
            scalar Name extending String;
            """
        );

        await Assert.That(ids).DoesNotContain("ORM397");
    }

    [Test]
    [Arguments("String", "ORM065")]
    [Arguments("Long", "ORM398")]
    public async Task Parameter_after_take_is_refused_once(string type, string id)
    {
        var ids = Ids(
            $$"""
            module app;
            scalar Cursor extending {{type}} @csharp("A.Cursor");
            entity User { id: Int @primary; }
            stream query q(n: Cursor) { from u in User order by u.id take n select u }
            """
        );

        await Assert.That(ids).IsEquivalentTo([id]);
    }

    // One value that goes into a collection is bound inside of it, and is of one kind all the same.
    [Test]
    [Arguments("DateTime", "r.stamps += at", "UtcInstant.From(at)")]
    [Arguments("DateTime", "r.stamps -= at", "UtcInstant.From(at)")]
    [Arguments("DateTime", "r.stamp_of[\"k\"] = at", "UtcInstant.From(at)")]
    [Arguments("DateTime", "r.of_stamp[at] = \"v\"", "UtcInstant.From(at)")]
    [Arguments("LocalDateTime", "r.walls += at", "WallClockDateTime.From(at)")]
    [Arguments("Stamp", "r.stamps += at", "UtcInstant.From(global::App.StampConverter.ToDatabase(")]
    [Arguments(
        "Stamp",
        "r.stamp_of[\"k\"] = at",
        "UtcInstant.From(global::App.StampConverter.ToDatabase("
    )]
    [Arguments(
        "Stamp",
        "r.of_stamp[at] = \"v\"",
        "UtcInstant.From(global::App.StampConverter.ToDatabase("
    )]
    [Arguments(
        "Local",
        "r.walls += at",
        "WallClockDateTime.From(global::App.LocalConverter.ToDatabase("
    )]
    public async Task Date_that_goes_into_a_collection_is_checked_before_the_first_statement(
        string type,
        string change,
        string check
    )
    {
        var schema = $$"""
            module app;

            scalar Stamp extending DateTime @csharp("Domain.Stamp", converter: "App.StampConverter");
            scalar Local extending LocalDateTime @csharp("Domain.Local", converter: "App.LocalConverter");

            entity Record {
              id: Int @primary;
              label: String?;
              stamps: List<DateTime>;
              walls: Set<LocalDateTime>;
              stamp_of: Map<String, DateTime>;
              of_stamp: Map<DateTime, String>;
            }

            mutation note(id: Int, at: {{type}}) {
              atomic {
                with old = (update Record r where r.id == id set { r.label = "a" } returning r.id)
                update Record r where r.id == old set { {{change}} }
              }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(schema, Domain);

        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();
        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
        await Assert.That(ChecksOf(Generated(schema, " Note("))).Contains(check);
    }

    // The type may be a class, which can be null, or a struct, which C# compares with no null.
    [Test]
    [Arguments("email: List<Email>", "u.email in email")]
    [Arguments("level: List<Level>", "u.level in level")]
    [Arguments("seen: List<Stamp>", "u.seen in seen")]
    public async Task List_is_checked_for_nulls_without_an_empty_block(
        string parameter,
        string condition
    )
    {
        var schema =
            Schema
            + $$"""

                mutation relink(id: UserId, code: Code, {{parameter}}) {
                  atomic {
                    with old = (update User u where u.id == id set { u.code = code } returning u.id)
                    update User u where {{condition}} set { u.boss = old }
                  }
                }
                """;

        var errors = GeneratedCodeCompilation.Errors(schema, Domain, "CS0162", "CS8794");
        var checks = ChecksOf(Generated(schema, " Relink("));

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
        await Assert.That(checks).Contains("a list holds no null");
        await Assert.That(Regex.IsMatch(checks, @"\{\s*\}\s*(else|\r?\n)")).IsFalse();
    }

    // One of two literals is written in the unit as one is.
    [Test]
    public async Task Choice_of_literals_is_of_the_type_of_the_user_beside_it()
    {
        const string units = """

            stream query picks() {
              from u in User
              select {
                mail = u.email ?? (u.code == "x" ? "a" : "b")
                code = u.code == "x" ? (u.level == 1 ? "a" : "b") : u.code
                level = u.level ?? (u.code == "x" ? 1 : 2)
                deep = u.level ?? (u.code == "x" ? 1 : (u.code == "y" ? 2 : 3))
                wide = u.level ?? (u.code == "x" ? 1 : 3000000000)
                plain = u.code == "x" ? "a" : "b"
              }
            }
            """;

        const string use = """
            namespace Use
            {
                using Domain;
                using Schema.App;

                public static class Uses
                {
                    public static async System.Threading.Tasks.Task All(Goodb.Abstractions.Sessions.ISession session)
                    {
                        await foreach (var x in session.Picks())
                        {
                            Email mail = x.Mail;
                            Code? code = x.Code;
                            Level level = x.Level;
                            Level deep = x.Deep;
                            long wide = x.Wide;
                            string plain = x.Plain;
                        }
                    }
                }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(Schema + units, Domain + use);

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    // 'Equals(object)' is the only one that an enum has.
    private const string Badges = """
        module app;

        scalar Status extending String @csharp("Domain.Status", converter: "App.StatusConverter");
        scalar Code extending String @csharp("Domain.Code");

        entity Owner { id: Int @primary; badges: Set<Badge>; marks: Set<Mark>; }
        entity Badge { status: Status; number: Int; owner: Owner; rules { primary(status, number); } }
        entity Mark { badge: Badge; place: Int; owner: Owner; rules { primary(badge, place); } }
        """;

    [Test]
    public async Task Key_of_a_set_compares_a_type_of_the_user_with_its_comparer()
    {
        const string schema =
            Badges
            + """

                stream query shaped() {
                  from o in Owner
                  select o { badges: { status, number }, marks: { place, badge: { status, number } } }
                }
                """;

        const string same =
            "global::System.Collections.Generic.EqualityComparer<global::Domain.Status>.Default.Equals";

        var errors = GeneratedCodeCompilation.Errors(schema, Domain);
        var written = Generated(schema, " Shaped(");

        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
        await Assert
            .That(written)
            .Contains($"{same}(x.Status, y.Status) && x.Number.Equals(y.Number)");
        await Assert.That(written).Contains($"{same}(x.Badge.Status, y.Badge.Status)");
    }

    // The property of a type of 'into' may be of another type, which the value converts to by itself.
    [Test]
    [Arguments("public sealed record Card(Status Status, int Number);")]
    [Arguments("public sealed record Card(Shown Status, int Number);")]
    public async Task Key_of_a_type_of_into_is_compared_as_the_property_it_has(string card)
    {
        const string schema =
            Badges
            + """

                stream query shaped() {
                  from o in Owner
                  select o { badges: { status, number } into Domain.Card }
                }
                """;

        var types = $$"""

            namespace Domain
            {
                public readonly record struct Shown(Status Value)
                {
                    public static implicit operator Shown(Status value) => new(value);
                }

                {{card}}
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(schema, Domain + types);
        var written = Generated(schema, " Shaped(");

        await Assert.That(Filled.Diagnostics(schema)).IsEmpty();

        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
        await Assert.That(written).DoesNotContain("a0.Equals(b0)").And.Contains("a1.Equals(b1)");
    }

    // Two files say what the scalar extends: the first by its path has it, whatever the order given.
    [Test]
    [Arguments(new[] { 0, 1, 2 })]
    [Arguments(new[] { 2, 1, 0 })]
    public async Task Type_of_a_session_value_does_not_depend_on_the_order_of_the_files(int[] order)
    {
        TestAdditionalText[] files =
        [
            new("schema/a.goql", "module app;\nscalar Tenant extending Uuid;"),
            new("schema/b.goql", "module app;\nscalar Tenant extending String;"),
            new("schema/c.goql", "module app;\nsession tenant: Tenant;"),
        ];

        var written = GeneratorTestHarness
            .CreateDriver([.. order.Select(x => files[x])])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .GeneratedTrees.Select(x => x.ToString());

        await Assert.That(string.Join('\n', written)).Contains("global::System.Guid Tenant");
    }

    // The value is kept with the base: without it the policy, the default and the unit would each say that there is none.
    [Test]
    public async Task Session_value_of_a_refused_type_is_told_once()
    {
        var ids = Ids(
            """
            module app;

            scalar Tenant extending Uuid @csharp("Domain.class");
            session tenant: Tenant;

            entity Note { id: Int @primary; tenant: Tenant @default(session::tenant); rules { postgres::policy(tenant == session::tenant); } }

            stream query mine() { from n in Note where n.tenant == session::tenant select n }
            """
        );

        await Assert.That(ids).IsEquivalentTo(["ORM395"]);
    }

    [Test]
    public async Task Refused_type_is_told_once_beside_an_entity_of_its_name()
    {
        var ids = Ids(
            "module app;\nscalar Email extending String @csharp(\"Domain.class\");",
            """
            module app;
            entity User { id: Int @primary; email: String; }
            stream query q(email: Email) { from u in User where u.email == email select u }
            """,
            "module other;\nentity Email { id: Int @primary; }"
        );

        await Assert.That(ids).IsEquivalentTo(["ORM395"]);
    }

    [Test]
    public async Task Map_of_two_types_of_the_user_is_refused_for_both()
    {
        var said = Filled.Diagnostics(
            Schema,
            "stream query q(map: Map<Code, Email>) { from u in User select u }"
        );

        await Assert.That(said.Length).IsEqualTo(2);
        await Assert.That(said[0]).StartsWith("ORM396").And.Contains("Code");
        await Assert.That(said[1]).StartsWith("ORM396").And.Contains("Email");
    }

    // What a mutation does before the block that holds its statements.
    private static string ChecksOf(string method) =>
        method[..method.IndexOf("JoinOrBeginTransactionAsync", System.StringComparison.Ordinal)];

    private static string Generated(string schema, string containing) =>
        GeneratorTestHarness
            .CreateDriver([new TestAdditionalText("schema/app.goql", schema)])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .GeneratedTrees.Select(x => x.ToString())
            .First(x => x.Contains(containing));

    private static string[] Ids(params string[] files) =>
        [.. Run(files).Diagnostics.Select(x => x.Id)];

    private static GeneratorDriverRunResult Run(params string[] files) =>
        GeneratorTestHarness
            .CreateDriver([
                .. files.Select((x, i) => new TestAdditionalText($"schema/app{i}.goql", x)),
            ])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
