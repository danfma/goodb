using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Feature 052 where it meets types of the user (045) and <c>Bytes</c> (054): a missing value reaches no converter and
/// no guard, and what 052 refuses is refused for them too.
/// </summary>
public sealed class MissingUserTypeTests
{
    private const string Schema = """
        module app

        scalar Email extending String @csharp("Domain.Email", converter: "App.EmailConverter")
        scalar Handle extending String @csharp("Domain.Handle", converter: "App.HandleConverter")
        scalar MemberId extending Uuid @csharp("Domain.MemberId", converter: "App.MemberIdConverter")
        scalar TokenId extending Uuid @csharp("Domain.TokenId", converter: "App.TokenIdConverter")
        scalar Visit extending DateTime @csharp("Domain.Visit", converter: "App.VisitConverter")
        scalar Deadline extending DateTime @csharp("Domain.Deadline", converter: "App.DeadlineConverter")

        entity Sheet {
          id: Int @primary
          email: Email?
          handle: Handle?
          member: MemberId?
          token: TokenId?
          visit: Visit?
          deadline: Deadline?
          raw: Bytes?
          tags: Set<String>
        }

        entity Slot { owner: MemberId; at: Visit; number: Int; rules { primary(owner, at, number) } }

        entity Seat { holder: TokenId; due: Deadline; code: Email; rules { primary(holder, due, code) } }

        entity Booking {
          id: Int @primary
          owner: MemberId
          at: Visit
          holder: TokenId
          due: Deadline
          slot: Slot? by (owner shared, at shared, number)
          seat: Seat? by (holder shared, due shared, code)
          spare: Slot?
          sheet: Sheet?
        }

        entity Person { id: TokenId @primary }

        entity Visitor { id: Int @primary; person: Person? }
        """;

    private const string Units = """
        mutation add_sheet(
          id: Int, email: Email?, handle: Handle?, member: MemberId?, token: TokenId?, visit: Visit?,
          deadline: Deadline?, raw: Bytes?
        ) {
          insert Sheet s {
            s.id = id; s.email = email; s.handle = handle; s.member = member; s.token = token; s.visit = visit
            s.deadline = deadline; s.raw = raw
          } returning s
        }

        mutation set_sheet(
          id: Int, email: Email?, handle: Handle?, member: MemberId?, token: TokenId?, visit: Visit?,
          deadline: Deadline?, raw: Bytes?
        ) {
          update Sheet s where s.id == id
          set {
            s.email = email; s.handle = handle; s.member = member; s.token = token; s.visit = visit
            s.deadline = deadline; s.raw = raw
          }
          returning one s
        }

        mutation clear_sheet(id: Int) {
          update Sheet s where s.id == id
          set {
            s.email = null; s.handle = null; s.member = null; s.token = null; s.visit = null; s.deadline = null
            s.raw = null
          }
          returning one s
        }

        mutation upsert_sheet(
          id: Int, email: Email?, handle: Handle?, member: MemberId?, token: TokenId?, visit: Visit?,
          deadline: Deadline?, raw: Bytes?
        ) {
          insert Sheet s matched by s.id { s.id = id }
          else update {
            s.email = email; s.handle = handle; s.member = member; s.token = token; s.visit = visit
            s.deadline = deadline; s.raw = raw
          }
        }

        mutation fill_sheet(
          id: Int, email: Email?, handle: Handle?, member: MemberId?, token: TokenId?, visit: Visit?,
          deadline: Deadline?, raw: Bytes?
        ) {
          update Sheet s where s.id == id
          set {
            s.email = email ?? s.email; s.handle = handle ?? s.handle; s.member = member ?? s.member
            s.token = token ?? s.token; s.visit = visit ?? s.visit; s.deadline = deadline ?? s.deadline
            s.raw = raw ?? s.raw
          }
        }

        query or_else(
          email: Email?, handle: Handle?, member: MemberId?, token: TokenId?, visit: Visit?, deadline: Deadline?,
          raw: Bytes?
        ) {
          from s in Sheet
          select {
            email = email ?? s.email; handle = s.handle ?? handle; member = member ?? s.member
            token = token ?? s.token; visit = visit ?? s.visit; deadline = deadline ?? s.deadline
            raw = raw ?? s.raw
          }
        }

        mutation add_booking(
          id: Int, owner: MemberId, at: Visit, holder: TokenId, due: Deadline, slot: Slot?, seat: Seat?, spare: Slot?
        ) {
          insert Booking b {
            b.id = id; b.owner = owner; b.at = at; b.holder = holder; b.due = due; b.slot = slot; b.seat = seat
            b.spare = spare
          } returning b
        }

        mutation set_booking(id: Int, slot: Slot?, seat: Seat?, spare: Slot?) {
          update Booking b where b.id == id set { b.slot = slot; b.seat = seat; b.spare = spare } returning one b
        }

        mutation clear_booking(id: Int) {
          update Booking b where b.id == id set { b.slot = null; b.seat = null; b.spare = null; b.sheet = null }
        }

        mutation upsert_booking(
          id: Int, owner: MemberId, at: Visit, holder: TokenId, due: Deadline, slot: Slot?, seat: Seat?
        ) {
          insert Booking b matched by b.id { b.id = id; b.owner = owner; b.at = at; b.holder = holder; b.due = due }
          else update { b.slot = slot; b.seat = seat }
        }

        mutation move_booking(id: Int, next: Int, spare: Slot?, seat: Seat?) {
          with moved = (update Booking b where b.id == id set { b.spare = spare } returning one b.id)
          update Booking b where b.id == next set { b.seat = seat }
        }

        mutation add_visitor(id: Int, person: TokenId?) {
          insert Visitor v { v.id = id; v.person.id = person } returning v
        }

        mutation set_visitor(id: Int, person: TokenId?) {
          update Visitor v where v.id == id set { v.person.id = person }
        }
        """;

    private const string Domain = """
        #nullable enable
        namespace Domain
        {
            public sealed record Email(string Value);
            public readonly record struct Handle(string Value);
            public readonly record struct MemberId(System.Guid Value);
            public sealed record TokenId(System.Guid Value);
            public readonly record struct Visit(System.DateTime Value);
            public sealed record Deadline(System.DateTime Value);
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

            public sealed class HandleConverter : IDatabaseConverter<Handle, string>
            {
                public static Handle FromDatabase(string value) => new(value);
                public static string ToDatabase(Handle value) => value.Value;
            }

            public sealed class MemberIdConverter : IDatabaseConverter<MemberId, System.Guid>
            {
                public static MemberId FromDatabase(System.Guid value) => new(value);
                public static System.Guid ToDatabase(MemberId value) => value.Value;
            }

            public sealed class TokenIdConverter : IDatabaseConverter<TokenId, System.Guid>
            {
                public static TokenId FromDatabase(System.Guid value) => new(value);
                public static System.Guid ToDatabase(TokenId value) => value.Value;
            }

            public sealed class VisitConverter : IDatabaseConverter<Visit, System.DateTime>
            {
                public static Visit FromDatabase(System.DateTime value) => new(value);
                public static System.DateTime ToDatabase(Visit value) => value.Value;
            }

            public sealed class DeadlineConverter : IDatabaseConverter<Deadline, System.DateTime>
            {
                public static Deadline FromDatabase(System.DateTime value) => new(value);
                public static System.DateTime ToDatabase(Deadline value) => value.Value;
            }
        }
        """;

    // The generated code treats every warning of nullability as a consumer with them as errors would.
    [Test]
    public async Task Every_place_takes_a_missing_value_and_compiles()
    {
        var errors = GeneratedCodeCompilation.Errors(
            [
                new TestAdditionalText("schema/app0.goql", Schema),
                new TestAdditionalText("schema/app1.goql", $"module app\n{Units}"),
            ],
            Domain
        );

        await Assert.That(Filled.DiagnosticsOfTwoFiles(Schema, Units)).IsEmpty();
        await Assert.That(errors.Select(x => x.ToString())).IsEmpty();
    }

    [Test]
    [Arguments("query q(p: Email?) { from s in Sheet where s.email == p select s }")]
    [Arguments("query q(p: Email?) { from s in Sheet select { same = s.email == p } }")]
    [Arguments("query q(p: Visit?) { from s in Sheet select { later = s.visit > p } }")]
    [Arguments("query q(p: Handle?) { from s in Sheet where p != s.handle select s }")]
    [Arguments("query q(p: MemberId?) { from s in Sheet where s.member == p select s }")]
    [Arguments("query q(p: Visit?) { from s in Sheet where s.visit < p select s }")]
    [Arguments("query q(p: Deadline?) { from s in Sheet where s.deadline >= p select s }")]
    [Arguments("query q(p: Email?, o: Email) { from s in Sheet where o == p select s }")]
    [Arguments("query q(p: Email?) { from s in Sheet where p in [\"a\"] select s }")]
    [Arguments("query q(p: Email?) { from s in Sheet where p in s.tags select s }")]
    [Arguments("query q(p: Handle?) { from s in Sheet where contains(s.handle, p) select s }")]
    [Arguments("query q(p: Email?) { from s in Sheet where p like \"a%\" select s }")]
    [Arguments("query q(p: Bytes?) { from s in Sheet where s.raw == p select s }")]
    [Arguments("query q(p: Bytes?) { from s in Sheet where length(p) == 1 select s }")]
    [Arguments("query q(p: Slot?) { from b in Booking where b.spare == p select b }")]
    [Arguments("query q(p: TokenId?) { from v in Visitor where v.person.id == p select v }")]
    public async Task A_missing_value_is_not_compared(string unit)
    {
        var diagnostics = Filled.Diagnostics(Schema, unit);

        await Assert.That(diagnostics.Single()).Contains("'p' may be missing");
    }

    // A shared member is a member of the row and is required; a collection of values is never optional.
    [Test]
    [Arguments(
        "mutation m(p: MemberId?) { update Booking b where b.id == 1 set { b.owner = p } }",
        "owner"
    )]
    [Arguments("mutation m(p: Visit?) { update Booking b where b.id == 1 set { b.at = p } }", "at")]
    [Arguments(
        "mutation m() { update Booking b where b.id == 1 set { b.holder = null } }",
        "holder"
    )]
    [Arguments(
        "mutation m(p: Deadline?) { update Booking b where b.id == 1 set { b.due = p } }",
        "due"
    )]
    [Arguments("mutation m() { update Sheet s where s.id == 1 set { s.tags = null } }", "tags")]
    public async Task What_a_row_cannot_be_without_takes_none(string unit, string member)
    {
        var diagnostics = Filled.Diagnostics(Schema, unit);

        await Assert.That(diagnostics.Single()).Contains($"'{member}' is required");
    }

    [Test]
    public async Task A_part_of_a_missing_key_reaches_no_converter()
    {
        var generated = Filled.Generated(
            Schema,
            "mutation m(id: Int, spare: Slot?) { update Booking b where b.id == id set { b.spare = spare } }"
        );

        await Assert.That(generated).DoesNotContain("ToDatabase(spare?.");
    }
}
