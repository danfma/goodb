using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A scalar with <c>@csharp</c> has the type of the user wherever the generated C# had that of its base (045).</summary>
public sealed class CSharpTypeTests
{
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

        @primary(code, number)
        entity Ticket { code: Code; number: Int; owner: User; title: String; }

        entity Note { id: Int @primary; ticket: Ticket; }
        """;

    private const string Units = """
        module app;

        query by_id(id: UserId) { from u in User where u.id == id select u }

        query by_email(email: Email) { from u in User where u.email == email select u }

        query by_optional(email: optional Email, level: optional Level, seen: optional Stamp, wall: optional Local) {
          from u in User
          where u.email == email when email
          where u.level == level when level
          where u.seen == seen when seen
          where u.wall == wall when wall
          order by u.email
          select u
        }

        query by_emails(emails: List<Email>, levels: List<Level>, walls: List<Local>) {
          from u in User
          where u.email in emails && u.level in levels && u.wall in walls
          select u
        }

        query pick() {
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

        query shaped() {
          from u in User
          select u { email, level, boss: { email, code }, tickets: { code, number, title } }
        }

        query extremes() {
          from t in Ticket
          select {
            t.code
            top = (from u in User select u.email).Max()
            low = (from u in User select u.level).Min()
          }
        }

        query lets() {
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
          insert Ticket t { t.code = code t.number = 2 t.owner = user t.title = "b" }
        }

        query notes(key: Ticket) { from n in Note where n.ticket == key select n }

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

        query maybe_notes(key: optional Ticket) { from n in Note where n.ticket == key when key select n }

        mutation retag(id: UserId, emails: List<Email>) {
          update User u where u.id == id set { u.tags = emails } returning u
        }

        mutation tag_more(id: UserId, emails: List<Email>) {
          update User u where u.id == id set { u.tags += emails } returning u
        }

        mutation untag(id: UserId, email: Email) {
          update User u where u.id == id set { u.tags -= email } returning u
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

            @primary(tenant, number)
            entity Locker { tenant: Held; number: Int; }

            entity Loan { id: Int @primary; tenant: Owned; locker: Locker(tenant: tenant); }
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
        "entity User { id: Int @primary; }\nquery q(mails: Set<Email>) { from u in User select u }"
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
    public async Task Parameter_of_a_type_of_the_user_after_take_is_refused()
    {
        var ids = Ids(
            """
            module app;
            scalar Size extending Int @csharp("A.Size");
            entity User { id: Int @primary; }
            query q(size: Size) { from u in User order by u.id take size select u }
            """
        );

        await Assert.That(ids).Contains("ORM398");
    }

    [Test]
    public async Task Parameter_of_a_scalar_without_a_type_of_the_user_is_no_parameter_type()
    {
        var ids = Ids(
            """
            module app;
            scalar Name extending String;
            entity User { id: Int @primary; name: Name; }
            query q(name: Name) { from u in User where u.name == name select u }
            """
        );

        await Assert.That(ids).Contains("ORM001");
    }

    private static string[] Ids(params string[] files)
    {
        var driver = GeneratorTestHarness.CreateDriver([
            .. files.Select((x, i) => new TestAdditionalText($"schema/app{i}.goql", x)),
        ]);

        return
        [
            .. driver
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics.Select(x => x.Id),
        ];
    }
}
