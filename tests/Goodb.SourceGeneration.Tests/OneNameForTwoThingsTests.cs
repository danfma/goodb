using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Where two things would have one name in C#, one of them is generated: the error of GoodbQL is told alone, without
/// errors of C# that follow from it, and what does not need the name stays (#251).
/// </summary>
public sealed class OneNameForTwoThingsTests
{
    // Of a file of its own, so that each case proves that the rest of its project is there.
    private const string Free = """
        entity Free { id: Int @primary; name: String }
        query names() { from f in Free select { f.name } }
        mutation wipe() { delete Free f where f.id == 1 }
        """;

    private static readonly Clash[] Clashes =
    [
        new(
            "an entity and a group",
            ["ORM054"],
            [
                """
                entity User { id: Int @primary; name: String }
                entity UsersGroup { id: Int @primary }
                group users { query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                 mutation del() { delete User u where u.id == 1 } }
                query ug() { from u in UsersGroup select u }
                """,
            ],
            """
            _ = session.Users.All();
            _ = session.Users.Del();
            """
        ),
        new(
            "an entity and a group of two files",
            ["ORM054"],
            [
                """
                entity User { id: Int @primary; name: String }
                group users { query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                 }
                """,
                """
                entity UsersGroup { id: Int @primary }
                group users { mutation del() { delete User u where u.id == 1 } }
                """,
                """
                group others { query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                }
                """,
            ],
            """
            _ = session.Users.All();
            _ = session.Users.Del();
            _ = session.Others.All();
            """
        ),
        new(
            "an entity and the class of the groups",
            ["ORM054"],
            [
                """
                entity User { id: Int @primary; name: String }
                entity AppGroups { id: Int @primary }
                group users { query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                 }
                query ug() { from u in AppGroups select u }
                """,
            ],
            """
            _ = session.Users.All();
            """
        ),
        new(
            "a record and a group",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                record UsersGroup { n: Int }
                group users { query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                 }
                mutation c(a: UsersGroup) { delete User x where x.id == a.n }
                """,
            ],
            """
            _ = session.Users.All();
            """
        ),
        new(
            "a record and the class of the groups",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                record AppGroups { n: Int }
                group users { query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                 }
                mutation c(a: AppGroups) { delete User x where x.id == a.n }
                """,
            ],
            """
            _ = session.Users.All();
            """
        ),
        new(
            "two queries",
            ["ORM057"],
            [
                """
                entity User { id: Int @primary; name: String }
                query q() { from u in User select u }
                query q() { from u in User select u }
                """,
            ],
            """
            _ = session.Q();
            """
        ),
        new(
            "two queries with other parameters and results",
            ["ORM057"],
            [
                """
                entity User { id: Int @primary; name: String }
                query q() { from u in User select { u.name } }
                query q(id: Int) { from u in User where u.id == id select { u.id } }
                """,
            ],
            """
            _ = session.Q();
            """
        ),
        new(
            "two queries of one name in C#",
            ["ORM057"],
            [
                """
                entity User { id: Int @primary; name: String }
                query a_b() { from u in User select { u.name } }
                query aB() { from u in User select { u.id } }
                """,
            ],
            """
            _ = session.AB();
            """
        ),
        new(
            "two queries of two files",
            ["ORM057"],
            [
                """
                entity User { id: Int @primary; name: String }
                query q() { from u in User select { u.name } }
                """,
                """
                query q() { from u in User select { u.name } }
                """,
            ],
            """
            _ = session.Q();
            """
        ),
        new(
            "a query and a mutation",
            ["ORM057"],
            [
                """
                entity User { id: Int @primary; name: String }
                query q() { from u in User select { u.name } }
                mutation q() { delete User u where u.id == 1 returning one { u.name } }
                """,
            ],
            """
            _ = session.Q();
            """
        ),
        new(
            "two mutations",
            ["ORM057"],
            [
                """
                entity User { id: Int @primary; name: String }
                mutation q() { delete User u where u.id == 1 }
                mutation q() { delete User u where u.id == 1 }
                """,
            ],
            """
            _ = session.Q();
            """
        ),
        new(
            "two queries of a group",
            ["ORM057"],
            [
                """
                entity User { id: Int @primary; name: String }
                group g { query q() { from u in User select { u.name } } query q() { from u in User select { u.name } } }
                """,
            ],
            """
            _ = session.G.Q();
            """
        ),
        new(
            "three units of a group of two files",
            ["ORM057"],
            [
                """
                entity User { id: Int @primary; name: String }
                group g { query q() { from u in User select { u.name } } }
                """,
                """
                group g { mutation q() { delete User u where u.id == 1 returning one { u.name } } query q() { from u in User select { u.name } } }
                """,
            ],
            """
            _ = session.G.Q();
            """
        ),
        new(
            "units and members of their group",
            ["ORM056"],
            [
                """
                entity User { id: Int @primary; name: String }
                group users { query session() { from u in User select u } query users_group() { from u in User select u } query to_string() { from u in User select u } query get_type() { from u in User select { u.name } } }
                """,
            ],
            """
            _ = session.Users;
            """
        ),
        new(
            "units and the classes that hold them",
            ["ORM055", "ORM115"],
            [
                """
                entity User { id: Int @primary; name: String }
                query get_type() { from u in User select u }
                query app_queries() { from u in User select u }
                mutation app_commands() { delete User u where u.id == 1 }
                query session_values() { from u in User select { u.name } }
                mutation dispose_async() { delete User u where u.id == 1 }
                """,
            ],
            string.Empty
        ),
        new(
            "an entity and the binding of another",
            ["ORM131"],
            [
                """
                entity X { id: Int @primary; n: Int }
                entity XBinding { id: Int @primary; n: Int }
                entity R { id: Int @primary; x: X; b: XBinding }
                query a() { from x in X select x }
                query b() { from x in XBinding select x }
                query c() { from r in R select r { id; x: { id }; b: { id } } }
                query d(b: XBinding) { from r in R where r.b == b select { r.id; r.x } }
                mutation e() { insert XBinding x { x.id = 1; x.n = 1 } }
                mutation f() { insert X x { x.id = 1; x.n = 1 } }
                """,
            ],
            """
            _ = session.A();
            _ = session.F();
            _ = new R { Id = 1, X = new XKey(1), B = new XBindingKey(1) };
            """
        ),
        new(
            "an entity and the binding of another in two files",
            ["ORM131"],
            [
                """
                entity XBinding { id: Int @primary; n: Int }
                query b() { from x in XBinding select x }
                """,
                """
                entity X { id: Int @primary; n: Int; xs: List<String>(table: "xs") }
                query a() { from x in X select x }
                mutation e() { insert XBinding x { x.id = 1; x.n = 1 } }
                """,
            ],
            """
            _ = session.A();
            """
        ),
        new(
            "two entities and two bindings",
            ["ORM131"],
            [
                """
                entity X { id: Int @primary }
                entity XBinding { id: Int @primary }
                entity XBindingBinding { id: Int @primary }
                query a() { from x in X select x }
                query b() { from x in XBinding select x }
                query c() { from x in XBindingBinding select x }
                """,
            ],
            """
            _ = session.A();
            """
        ),
        new(
            "a record and the binding of an entity",
            ["ORM131"],
            [
                """
                entity X { id: Int @primary; n: Int }
                record XBinding { n: Int }
                query a() { from x in X select x }
                mutation c(a: XBinding) { update X x where x.id == 1 set { x.n = a.n } }
                query i() { from x in X select { n = x.n } into Schema.App.XBinding }
                """,
            ],
            """
            _ = session.A();
            """
        ),
        new(
            "a record and an entity",
            ["ORM131"],
            [
                """
                entity A { id: Int @primary; n: Int }
                entity B { id: Int @primary }
                query a() { from x in A select x }
                """,
                """
                record A { n: Int }
                query c() { from b in B select b }
                """,
            ],
            """
            _ = session.A();
            _ = session.C();
            """
        ),
        new(
            "two records",
            ["ORM131"],
            [
                """
                record A { n: Int }
                entity B { id: Int @primary; as: List<A>(table: "as") }
                query c() { from b in B select b { id; as } }
                mutation d(as: List<A>) { update B b where b.id == 1 set { b.as = as } }
                """,
                """
                record A { m: Int }
                """,
            ],
            """
            _ = session.C();
            _ = session.D([new A(1)]);
            """
        ),
        new(
            "an entity and the class of the queries",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                entity AppQueries { id: Int @primary }
                query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                query c() { from x in AppQueries select x }
                """,
            ],
            """
            _ = session.All();
            """
        ),
        new(
            "an entity and the class of the mutations",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                entity AppCommands { id: Int @primary }
                mutation c() { delete AppCommands x where x.id == 1 }
                mutation d() { delete User x where x.id == 1 }
                """,
            ],
            """
            _ = session.D();
            """
        ),
        new(
            "a record and the class of the queries",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                record AppQueries { n: Int }
                query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                mutation c(a: AppQueries) { delete User x where x.id == a.n }
                """,
            ],
            """
            _ = session.All();
            """
        ),
        new(
            "an entity and a result",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                entity SomeResult { id: Int @primary }
                query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                query c() { from x in SomeResult select x }
                """,
            ],
            """
            _ = session.Some();
            """
        ),
        new(
            "a record and a result",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                record SomeResult { n: Int }
                query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                mutation c(a: SomeResult) { delete User x where x.id == a.n }
                """,
            ],
            """
            _ = session.Some();
            """
        ),
        new(
            "a record and a result of a mutation",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                record DelResult { n: Int }
                mutation del() { delete User u where u.id == 1 returning one { u.name } }
                """,
            ],
            """
            _ = session.Del();
            """
        ),
        new(
            "two results",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                group a { query b() { from u in User select { u.name } } }
                query a_b() { from u in User select { u.name } }
                query ab() { from u in User select { u.name } }
                """,
            ],
            """
            _ = session.A.B();
            _ = session.Ab();
            """
        ),
        new(
            "an entity and the values of the session",
            ["ORM131"],
            [
                """
                session tenant: Int
                entity AppSessionValues { id: Int @primary; tenant: Int; rules { postgres::policy(tenant == session.tenant) } }
                query a() { from x in AppSessionValues select x }
                query b() { from x in AppSessionValues where x.tenant == session.tenant select { x.id } }
                """,
            ],
            """
            _ = new AppSessionValues { Tenant = 1 };
            """
        ),
        new(
            "two entities that differ in case",
            ["ORM131"],
            [
                """
                entity Ab { id: Int @primary; a: Int }
                @table("alt") entity AB { id: Int @primary; b: Int }
                entity R { id: Int @primary; u: AB }
                query b() { from x in Ab select x }
                query c() { from r in R select { r.u } }
                """,
            ],
            """
            _ = session.B();
            """
        ),
        new(
            "a record that holds the key of the second of them",
            ["ORM131"],
            [
                """
                entity Ab { id: Int @primary; a: Int }
                @table("alt") entity AB { id: Int @primary; b: Int }
                record W { u: AB }
                query b() { from x in Ab select x }
                mutation d(w: W) { delete Ab a where a.id == 1 }
                """,
            ],
            """
            _ = session.B();
            """
        ),
        new(
            "two entities of two modules in one namespace",
            ["ORM131", "ORM632"],
            [
                """
                module app_x
                entity A { id: Int @primary; w: Int }
                @table("ra") entity R { id: Int @primary; one: A }
                query a() { from x in A select x }
                query k(a: A) { from r in R where r.one == a select { r.id } }
                """,
                """
                module appX
                @table("other") entity A { id: Int @primary; b: Int }
                entity S { id: Int @primary; one: A }
                query b() { from x in A select { x.b } }
                query c() { from x in A select x }
                query l(a: A) { from r in S where r.one == a select { r.id } }
                """,
            ],
            string.Empty
        ),
        new(
            "two records of one file",
            ["ORM413", "ORM131"],
            [
                """
                record A { n: Int }
                record A { m: Int }
                """,
                """
                entity B { id: Int @primary }
                query c() { from b in B select b }
                """,
            ],
            """
            _ = session.C();
            """
        ),
        new(
            "a group and the class of the groups",
            ["ORM054"],
            [
                """
                entity User { id: Int @primary; name: String }
                group app_groups { query all() { from u in User select u } }
                group others { query all() { from u in User select u } }
                """,
            ],
            """
            _ = session.Others.All();
            """
        ),
        new(
            "two entities with other keys, and who holds the key of the first",
            ["ORM013"],
            [
                """
                entity V { id: Int @primary; n: Int }
                entity Ok { id: Int @primary; one: V }
                query a() { from o in Ok select { o.one } }
                """,
                "entity V { a: Int; b: Int; rules { primary(a, b) } }",
            ],
            """
            _ = session.A();
            _ = new Ok { Id = 1, One = new VKey(1) };
            """
        ),
        new(
            "two entities with other keys",
            ["ORM013"],
            [
                """
                entity V { id: Int @primary; n: Int }
                query a() { from v in V select v }
                """,
                """
                entity V { a: Int; b: Int; rules { primary(a, b) } }
                entity R { id: Int @primary; u: V }
                query z() { from r in R select r }
                query w() { from r in R select { r.u } }
                """,
            ],
            """
            _ = session.A();
            """
        ),
        new(
            "a record and the table of a collection",
            ["ORM548"],
            [
                """
                entity P { id: Int @primary; tags: Set<String>(table: "a") }
                record P_tagsTableBinding { x: Int }
                query a() { from p in P select p { id; tags } }
                mutation c(t: P_tagsTableBinding) { update P p where p.id == t.x set { p.tags += "a" } }
                """,
            ],
            """
            _ = session.A();
            """
        ),
        new(
            "an entity and the table of a collection",
            ["ORM548"],
            [
                """
                entity P { id: Int @primary; tags: Set<String>(table: "a") }
                entity P_tagsTableBinding { id: Int @primary; x: Int }
                query a() { from p in P select p { id; tags } }
                query b() { from p in P_tagsTableBinding select p }
                """,
            ],
            """
            _ = session.A();
            """
        ),
        new(
            "the table of a collection and an entity before it",
            ["ORM548"],
            [
                """
                entity P_tagsTableBinding { id: Int @primary; x: Int }
                entity P { id: Int @primary; tags: Set<String>(table: "a") }
                query a() { from p in P select p { id; tags } }
                query b() { from p in P_tagsTableBinding select p }
                """,
            ],
            """
            _ = session.A();
            """
        ),
        new(
            "an entity and a key of several members",
            ["ORM343"],
            [
                """
                entity Pair { a: Int; b: Int; n: String; rules { primary(a, b) } }
                entity Held { id: Int @primary; pair: Pair }
                query hp() { from h in Held select { h.pair } }
                query hs(p: Pair) { from h in Held where h.pair == p select { h.id } }
                mutation mp() { insert Pair p { p.a = 1; p.b = 2; p.n = "" } }
                query pairs() { from p in Pair select p }
                mutation mh(p: Pair) { insert Held h { h.id = 1; h.pair = p } }
                entity PairKey { id: Int @primary }
                query x() { from a in PairKey select a }
                """,
            ],
            """
            _ = session.Pairs();
            _ = session.Hs(new PairKey(1, 2));
            """
        ),
        new(
            "an entity and a key",
            ["ORM632"],
            [
                """
                entity One { id: Int @primary; n: String }
                entity Of { id: Int @primary; one: One }
                query op() { from h in Of select { h.one } }
                query os(p: One) { from h in Of where h.one == p select { h.id } }
                mutation mo() { insert One p { p.id = 1; p.n = "" } }
                query ones() { from p in One select p }
                mutation moo(p: One) { insert Of h { h.id = 1; h.one = p } }
                entity OneKey { id: Int @primary }
                query x() { from a in OneKey select a }
                query y(k: OneKey) { from a in OneKey where a.id == 1 select a }
                """,
            ],
            """
            _ = session.Ones();
            _ = session.Os(new OneKey(1));
            """
        ),
        new(
            "a record and a key",
            ["ORM632"],
            [
                """
                entity One { id: Int @primary; n: String }
                entity Of { id: Int @primary; one: One }
                query op() { from h in Of select { h.one } }
                query os(p: One) { from h in Of where h.one == p select { h.id } }
                mutation mo() { insert One p { p.id = 1; p.n = "" } }
                query ones() { from p in One select p }
                mutation moo(p: One) { insert Of h { h.id = 1; h.one = p } }
                record OneKey { n: Int }
                mutation x(a: OneKey) { delete One p where p.id == a.n }
                """,
            ],
            """
            _ = session.Ones();
            _ = session.Os(new OneKey(1));
            """
        ),
        new(
            "an entity and an alternate key",
            ["ORM632"],
            [
                """
                entity Room { id: Int @primary; tenant: Int; code: String; rules { unique(tenant, code) } }
                entity Desk { id: Int @primary; room: Room by (tenant, code) }
                query dr() { from d in Desk select { d.room } }
                query dp(r: Room by (tenant, code)) { from d in Desk where d.room == r select { d.id } }
                query rooms() { from r in Room select r }
                mutation mr() { insert Room r { r.id = 1; r.tenant = 1; r.code = "" } }
                mutation md(r: Room by (tenant, code)) { insert Desk d { d.id = 1; d.room = r } }
                query dn() { from d in Desk select { d.id; n = d.room.id } }
                entity RoomByTenantAndCode { id: Int @primary }
                query x() { from a in RoomByTenantAndCode select a }
                """,
            ],
            """
            _ = session.Rooms();
            _ = session.Dp(new RoomByTenantAndCode(1, ""));
            """
        ),
        new(
            "an entity and an alternate key in three files",
            ["ORM632"],
            [
                """
                entity Desk { id: Int @primary; room: Room by (tenant, code) }
                query dr() { from d in Desk select { d.room } }
                query dp(r: Room by (tenant, code)) { from d in Desk where d.room == r select { d.id } }
                query rooms() { from r in Room select r }
                mutation mr() { insert Room r { r.id = 1; r.tenant = 1; r.code = "" } }
                mutation md(r: Room by (tenant, code)) { insert Desk d { d.id = 1; d.room = r } }
                query dn() { from d in Desk select { d.id; n = d.room.id } }
                """,
                """
                entity RoomByTenantAndCode { id: Int @primary }
                query x() { from a in RoomByTenantAndCode select a }
                """,
                """
                entity Room { id: Int @primary; tenant: Int; code: String; rules { unique(tenant, code) } }
                """,
            ],
            """
            _ = session.Rooms();
            _ = session.Dp(new RoomByTenantAndCode(1, ""));
            """
        ),
        new(
            "a record and an alternate key",
            ["ORM632"],
            [
                """
                entity Room { id: Int @primary; tenant: Int; code: String; rules { unique(tenant, code) } }
                entity Desk { id: Int @primary; room: Room by (tenant, code) }
                query dr() { from d in Desk select { d.room } }
                query dp(r: Room by (tenant, code)) { from d in Desk where d.room == r select { d.id } }
                query rooms() { from r in Room select r }
                mutation mr() { insert Room r { r.id = 1; r.tenant = 1; r.code = "" } }
                mutation md(r: Room by (tenant, code)) { insert Desk d { d.id = 1; d.room = r } }
                query dn() { from d in Desk select { d.id; n = d.room.id } }
                record RoomByTenantAndCode { n: Int }
                mutation x(a: RoomByTenantAndCode) { delete Room p where p.id == a.n }
                """,
            ],
            """
            _ = session.Rooms();
            _ = session.Dp(new RoomByTenantAndCode(1, ""));
            """
        ),
        new(
            "two keys of an entity",
            ["ORM632"],
            [
                """
                entity P { id: Int @primary; aAndB: Int @unique; a: Int; b: Int; rules { unique(a, b) } }
                entity Z { id: Int @primary; one: P by (a, b); two: P by (aAndB) }
                query y() { from q in Z select { q.two } }
                query z() { from q in Z select q }
                query v() { from p in P select p }
                """,
            ],
            """
            _ = session.V();
            """
        ),
        new(
            "keys of two entities",
            ["ORM632"],
            [
                """
                entity A { id: Int @primary; b_key: Int @unique }
                entity AByB { id: Int @primary; n: Int }
                entity Z { id: Int @primary; one: A by (b_key); two: AByB }
                record W { one: A by (b_key); two: AByB }
                query y() { from q in Z select { q.one; q.two } }
                query z() { from q in Z select q }
                query w(p: A by (b_key), o: AByB) { from q in Z where q.one == p && q.two == o select { q.id } }
                query v() { from p in A select p }
                query u() { from p in AByB select p }
                mutation i() { insert AByB x { x.id = 1; x.n = 1 } }
                mutation j(w: W) { insert Z z { z.id = 1; z.one = w.one; z.two = w.two } }
                """,
            ],
            """
            _ = session.V();
            """
        ),
        new(
            "keys of two types and an entity that holds the later one, of one file",
            ["ORM632"],
            [
                """
                entity A { id: Int @primary; b_key: String @unique }
                entity AByB { id: Int @primary; n: Int }
                entity Z { id: Int @primary; two: AByB }
                query z() { from q in Z select q }
                entity Y { id: Int @primary; one: A by (b_key) }
                query v() { from p in A select p }
                query y() { from q in Y select { q.one } }
                """,
            ],
            """
            _ = session.V();
            _ = session.Y();
            _ = new AByBKey("b");
            """,
            "Z"
        ),
        new(
            "keys of two types and a record that holds the later one, of one file",
            ["ORM632"],
            [
                """
                entity A { id: Int @primary; b_key: String @unique }
                entity AByB { id: Int @primary; n: Int }
                record W { two: AByB }
                entity Y { id: Int @primary; one: A by (b_key) }
                query v() { from p in A select p }
                query y() { from q in Y select { q.one } }
                """,
            ],
            """
            _ = session.V();
            _ = session.Y();
            _ = new AByBKey("b");
            """,
            "W"
        ),
        new(
            "keys of two types and an entity that holds the later one, in the file of the later key",
            ["ORM632"],
            [
                """
                entity A { id: Int @primary; b_key: String @unique }
                entity Y { id: Int @primary; one: A by (b_key) }
                query v() { from p in A select p }
                query y() { from q in Y select { q.one } }
                """,
                """
                entity AByB { id: Int @primary; n: Int }
                entity Z { id: Int @primary; two: AByB }
                query z() { from q in Z select q }
                """,
            ],
            """
            _ = session.V();
            _ = session.Y();
            _ = new AByBKey("b");
            """,
            "Z"
        ),
        new(
            "keys of two types and a record that holds the later one, in the file of the later key",
            ["ORM632"],
            [
                """
                entity A { id: Int @primary; b_key: String @unique }
                entity Y { id: Int @primary; one: A by (b_key) }
                query v() { from p in A select p }
                query y() { from q in Y select { q.one } }
                """,
                """
                entity AByB { id: Int @primary; n: Int }
                record W { two: AByB }
                """,
            ],
            """
            _ = session.V();
            _ = session.Y();
            _ = new AByBKey("b");
            """,
            "W"
        ),
        new(
            "a view and a group",
            ["ORM054"],
            [
                """
                entity User { id: Int @primary; name: String }
                view UsersGroup { from u in User select { u.name } }
                group users {
                  query all() { from u in User select u }
                  query some() { from u in User select { u.name } }
                }
                query v() { from x in UsersGroup select x }
                """,
            ],
            """
            _ = session.Users.All();
            """,
            "UsersGroupBinding"
        ),
        new(
            "a materialized view and a group",
            ["ORM054"],
            [
                """
                entity User { id: Int @primary; name: String }
                @materialized view UsersGroup { from u in User select { u.name } rules { primary(name) } }
                group users { query all() { from u in User select u } }
                mutation again() { refresh UsersGroup }
                mutation both() { delete User u where u.id == 1; refresh UsersGroup }
                query kept() { from x in UsersGroup select x }
                """,
            ],
            """
            _ = session.Users.All();
            """
        ),
        new(
            "a view and the class of the groups",
            ["ORM054"],
            [
                """
                entity User { id: Int @primary; name: String }
                view AppGroups { from u in User select { u.name } }
                group users {
                  query all() { from u in User select u }
                  query some() { from u in User select { u.name } }
                }
                query v() { from x in AppGroups select x }
                """,
            ],
            """
            _ = session.Users.All();
            """,
            "AppGroupsBinding"
        ),
        new(
            "a view and the class of the queries",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                view AppQueries { from u in User select { u.name } }
                query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                query v() { from x in AppQueries select x }
                """,
            ],
            """
            _ = session.All();
            """,
            "AppQueriesBinding"
        ),
        new(
            "a view and the class of the mutations",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                view AppCommands { from u in User select { u.name } }
                mutation d() { delete User x where x.id == 1 }
                query v() { from x in AppCommands select x }
                """,
            ],
            """
            _ = session.D();
            """,
            "AppCommandsBinding"
        ),
        new(
            "a view and a result",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                view SomeResult { from u in User select { u.name } }
                query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                query v() { from x in SomeResult select x }
                """,
            ],
            """
            _ = session.Some();
            """,
            "SomeResultBinding"
        ),
        new(
            "a view and the binding of an entity",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                view UserBinding { from u in User select { u.name } }
                query all() { from u in User select u }
                query v() { from x in UserBinding select x }
                """,
            ],
            """
            _ = session.All();
            """,
            "UserBindingBinding"
        ),
        new(
            "a view and the values of the session",
            ["ORM131"],
            [
                """
                session tenant: Int
                entity User { id: Int @primary; name: String }
                view AppSessionValues { from u in User select { u.name } }
                query v() { from x in AppSessionValues select x }
                """,
            ],
            """
            _ = new AppSessionValues { Tenant = 1 };
            """,
            "AppSessionValuesBinding"
        ),
        new(
            "a view and the table of a collection",
            ["ORM548"],
            [
                """
                entity P { id: Int @primary; tags: Set<String>(table: "a") }
                view P_tagsTableBinding { from p in P select { p.id } }
                query a() { from p in P select p { id; tags } }
                query v() { from x in P_tagsTableBinding select x }
                """,
            ],
            """
            _ = session.A();
            """,
            "P_tagsTableBindingBinding"
        ),
        new(
            "a view and the key type of an entity",
            ["ORM343"],
            [
                """
                entity User { id: Int @primary; name: String }
                entity Pair { a: Int; b: Int; rules { primary(a, b) } }
                view PairKey { from u in User select { u.name } }
                query p() { from x in Pair select x }
                query v() { from x in PairKey select x }
                """,
            ],
            """
            _ = session.P();
            """,
            "PairKeyBinding"
        ),
        new(
            "a view and the type of an alternate key",
            ["ORM632"],
            [
                """
                entity User { id: Int @primary; name: String }
                entity A { id: Int @primary; b_key: String @unique }
                entity Y { id: Int @primary; one: A by (b_key) }
                view AByBKey { from u in User select { u.name } }
                query y() { from q in Y select { q.one } }
                query v() { from x in AByBKey select x }
                """,
            ],
            """
            _ = session.Y();
            _ = new AByBKey("b");
            """,
            "AByBKeyBinding"
        ),
        new(
            "a view and the key extensions of the module",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                view AppKeyExtensions { from u in User select { u.name } }
                query all() { from u in User select u }
                query v() { from x in AppKeyExtensions select x }
                """,
            ],
            """
            _ = session.All();
            _ = session.V();
            """
        ),
        new(
            "a view and a record",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                view A { from u in User select { u.name } }
                query v() { from x in A select x }
                """,
                """
                record A { n: Int }
                query c() { from u in User select u }
                """,
            ],
            """
            _ = session.V();
            _ = session.C();
            """
        ),
        new(
            "a view and an entity of two modules in one namespace",
            ["ORM131"],
            [
                """
                module app_x
                entity A { id: Int @primary; n: Int }
                query a() { from x in A select x }
                """,
                """
                module appX @schema("second")
                entity B { id: Int @primary; n: Int }
                view A { from x in B select { x.n } }
                query b() { from x in B select x }
                query v() { from x in A select x }
                """,
            ],
            """
            _ = global::Schema.AppX.AppXQueries.A(session);
            _ = global::Schema.AppX.AppXQueries.B(session);
            """
        ),
        new(
            "two views of two modules in one namespace",
            ["ORM131"],
            [
                """
                module app_x
                entity B { id: Int @primary; n: Int }
                view A { from x in B select { x.n } }
                query a() { from x in A select x }
                """,
                """
                module appX @schema("second")
                entity C { id: Int @primary; m: Int }
                view A { from x in C select { x.m } }
                query c() { from x in C select x }
                query v() { from x in A select x }
                """,
            ],
            """
            _ = global::Schema.AppX.AppXQueries.A(session);
            _ = global::Schema.AppX.AppXQueries.C(session);
            """
        ),
        new(
            "a view that reads a view that gives way",
            ["ORM054"],
            [
                """
                entity User { id: Int @primary; name: String }
                view UsersGroup { from u in User select { u.name } }
                group users {
                  query all() { from u in User select u }
                  query some() { from u in User select { u.name } }
                }
                view Brief { from x in UsersGroup select { x.name } }
                view Briefer { from x in Brief select { x.name } }
                view Sound { from u in User select { u.id } }
                query b() { from x in Briefer select x }
                query s() { from x in Sound select x }
                """,
            ],
            """
            _ = session.Users.All();
            _ = session.S();
            """,
            "Brief"
        ),
        new(
            "a view that reads a view that gives way, of an earlier file",
            ["ORM054"],
            [
                """
                view Brief { from x in UsersGroup select { x.name } }
                query b() { from x in Brief select x }
                """,
                """
                entity User { id: Int @primary; name: String }
                view UsersGroup { from u in User select { u.name } }
                group users {
                  query all() { from u in User select u }
                  query some() { from u in User select { u.name } }
                }
                """,
            ],
            """
            _ = session.Users.All();
            """,
            "BriefBinding"
        ),
        new(
            "a view that reads an entity that gives way",
            ["ORM054"],
            [
                """
                entity User { id: Int @primary; name: String }
                entity UsersGroup { id: Int @primary }
                group users {
                  query all() { from u in User select u }
                  query some() { from u in User select { u.name } }
                }
                view Small { from x in UsersGroup select { x.id } }
                query s() { from x in Small select x }
                """,
            ],
            """
            _ = session.Users.All();
            """,
            "Small"
        ),
        new(
            "keys of two types and a view that reads who holds the later one",
            ["ORM632"],
            [
                """
                entity A { id: Int @primary; b_key: String @unique }
                entity AByB { id: Int @primary; n: Int }
                entity Z { id: Int @primary; two: AByB }
                entity Y { id: Int @primary; one: A by (b_key) }
                view Ones { from y in Y select { y.one } }
                view Twos { from z in Z select { z.two } }
                query o() { from x in Ones select x }
                query t() { from x in Twos select x }
                """,
            ],
            """
            _ = session.O();
            """,
            "Twos"
        ),
        new(
            "an external view and a group",
            ["ORM054"],
            [
                """
                entity User { id: Int @primary; name: String }
                external view UsersGroup { name: String }
                group users {
                  query all() { from u in User select u }
                  query some() { from u in User select { u.name } }
                }
                query v() { from x in UsersGroup select x }
                """,
            ],
            """
            _ = session.Users.All();
            """,
            "UsersGroupBinding"
        ),
        new(
            "an external view and a result",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                external view SomeResult { name: String }
                query all() { from u in User select u }
                query some() { from u in User select { u.name } }
                query v() { from x in SomeResult select x }
                """,
            ],
            """
            _ = session.Some();
            """,
            "SomeResultBinding"
        ),
        new(
            "an external view and the key type of an entity",
            ["ORM343"],
            [
                """
                entity User { id: Int @primary; name: String }
                entity Pair { a: Int; b: Int; rules { primary(a, b) } }
                external view PairKey { name: String }
                query p() { from x in Pair select x }
                query v() { from x in PairKey select x }
                """,
            ],
            """
            _ = session.P();
            _ = new PairKey(1, 2);
            """,
            "PairKeyBinding"
        ),
        new(
            "an external view and the type of an alternate key",
            ["ORM632"],
            [
                """
                entity User { id: Int @primary; name: String }
                entity A { id: Int @primary; b_key: String @unique }
                entity Y { id: Int @primary; one: A by (b_key) }
                external view AByBKey { name: String }
                query y() { from q in Y select { q.one } }
                query v() { from x in AByBKey select x }
                """,
            ],
            """
            _ = session.Y();
            _ = new AByBKey("b");
            """,
            "AByBKeyBinding"
        ),
        new(
            "an external view and a record",
            ["ORM131"],
            [
                """
                entity User { id: Int @primary; name: String }
                external view A { name: String }
                query v() { from x in A select x }
                """,
                """
                record A { n: Int }
                query c() { from u in User select u }
                """,
            ],
            """
            _ = session.V();
            _ = session.C();
            """
        ),
        new(
            "an external view and a view of two modules in one namespace",
            ["ORM131"],
            [
                """
                module app_x
                external view A { name: String }
                query a() { from x in A select x }
                """,
                """
                module appX @schema("second")
                entity C { id: Int @primary; m: Int }
                view A { from x in C select { x.m } }
                query c() { from x in C select x }
                query v() { from x in A select x }
                """,
            ],
            """
            _ = global::Schema.AppX.AppXQueries.A(session);
            _ = global::Schema.AppX.AppXQueries.C(session);
            """
        ),
        new(
            "a view and an external view of two modules in one namespace",
            ["ORM131"],
            [
                """
                module app_x
                entity B { id: Int @primary; n: Int }
                view A { from x in B select { x.n } }
                query a() { from x in A select x }
                """,
                """
                module appX @schema("second")
                entity C { id: Int @primary; m: Int }
                external view A { name: String }
                query c() { from x in C select x }
                query v() { from x in A select x }
                """,
            ],
            """
            _ = global::Schema.AppX.AppXQueries.A(session);
            _ = global::Schema.AppX.AppXQueries.C(session);
            """
        ),
        new(
            "an external view and an entity of two modules in one namespace",
            ["ORM131"],
            [
                """
                module app_x
                entity A { id: Int @primary; n: Int }
                query a() { from x in A select x }
                """,
                """
                module appX @schema("second")
                entity B { id: Int @primary; n: Int }
                external view A { name: String }
                query b() { from x in B select x }
                query v() { from x in A select x }
                """,
            ],
            """
            _ = global::Schema.AppX.AppXQueries.A(session);
            _ = global::Schema.AppX.AppXQueries.B(session);
            """
        ),
        new(
            "an external view that gives way, and what reads it",
            ["ORM054"],
            [
                """
                entity User { id: Int @primary; name: String }
                external view UsersGroup { name: String }
                group users {
                  query all() { from u in User select u }
                  query some() { from u in User select { u.name } }
                }
                view Brief { from x in UsersGroup select { x.name } }
                view Sound { from u in User select { u.id } }
                query b() { from x in Brief select x }
                query e() { from x in UsersGroup select x }
                query s() { from x in Sound select x }
                """,
            ],
            """
            _ = session.Users.All();
            _ = session.S();
            """,
            "Brief"
        ),
        new(
            "keys of two types and an external view that holds the later one",
            ["ORM632"],
            [
                """
                entity A { id: Int @primary; b_key: String @unique }
                entity AByB { id: Int @primary; n: Int }
                external view Held { two: AByB }
                entity Y { id: Int @primary; one: A by (b_key) }
                query y() { from q in Y select { q.one } }
                query h() { from x in Held select x }
                """,
            ],
            """
            _ = session.Y();
            _ = new AByBKey("b");
            """,
            "Held"
        ),
    ];

    [Test]
    [MethodDataSource(nameof(EveryClash))]
    public async Task Only_the_error_of_the_name_is_told(Clash clash)
    {
        var files = clash.Files.Append(Free).Select(InAModule).ToArray();

        var caller = $$"""
            using Goodb.Abstractions.Sessions;
            using Schema.App;

            public static class Caller
            {
                public static void Call(ISession session)
                {
                    _ = session.Names();
                    _ = session.Wipe();
                    {{clash.Stays}}
                }
            }
            """;

        await Assert.That(Told(files).Distinct()).IsEquivalentTo(clash.Told);

        await Assert.That(GeneratedCodeCompilation.Errors(files, caller)).IsEmpty();

        if (clash.Withheld is { } withheld)
        {
            await Assert.That(DeclaredTypes(files)).DoesNotContain(withheld);
        }
    }

    // The compiler of today says CS0542 of a property in an extension block that is named as the class around it, and the
    // one that these tests use does not.
    [Test]
    public async Task A_group_named_as_the_class_that_declares_it_is_not_generated()
    {
        var generated = Run([
            InAModule("group app_groups { query all() { from f in Free select f } }"),
            InAModule(Free),
        ])
            .GeneratedTrees.Select(x => x.ToString());

        await Assert
            .That(generated.Where(x => x.Contains("AppGroups", StringComparison.Ordinal)))
            .IsEmpty();
    }

    // A view whose query is refused has no members, so nothing is written that would name its class or its binding
    // (099).
    [Test]
    public async Task Nothing_names_a_view_whose_query_is_refused()
    {
        string[] files =
        [
            InAModule(
                """
                view Wrong { from f in Free select { f.missing } }
                view Over { from w in Wrong select { w.missing } }
                view Sound { from f in Free select { f.name } }
                """
            ),
            InAModule("query w() { from x in Wrong select x }"),
            InAModule("query o() { from x in Over select x }"),
            InAModule("query s() { from x in Sound select x }"),
            InAModule(Free),
        ];

        var caller = """
            using Goodb.Abstractions.Sessions;
            using Schema.App;

            public static class Caller
            {
                public static void Call(ISession session)
                {
                    _ = session.Names();
                    _ = session.S();
                }
            }
            """;

        await Assert.That(GeneratedCodeCompilation.Errors(files, caller)).IsEmpty();
        await Assert.That(DeclaredTypes(files)).Contains("SoundBinding");
        await Assert.That(DeclaredTypes(files)).DoesNotContain("WrongBinding");
        await Assert.That(DeclaredTypes(files)).DoesNotContain("OverBinding");
    }

    public static IEnumerable<Clash> EveryClash() => Clashes;

    // A file says its module where it is not the one of all others.
    private static string InAModule(string file) =>
        file.StartsWith("module", StringComparison.Ordinal) ? file : "module app\n" + file;

    private static IEnumerable<string> Told(string[] files) =>
        Run(files).Diagnostics.Select(x => x.Id);

    private static IEnumerable<string> DeclaredTypes(string[] files) =>
        Run(files)
            .GeneratedTrees.SelectMany(x => x.GetRoot().DescendantNodes())
            .OfType<TypeDeclarationSyntax>()
            .Select(x => x.Identifier.Text);

    private static GeneratorDriverRunResult Run(string[] files) =>
        GeneratorTestHarness
            .CreateUntrackedDriver([
                .. files.Select((x, i) => new TestAdditionalText($"schema/app{i}.goql", x)),
            ])
            .RunGenerators(CSharpCompilation.Create("OneName"))
            .GetRunResult();

    /// <summary>A project in which two things need one name.</summary>
    /// <param name="Between">What the two are.</param>
    /// <param name="Told">The errors of GoodbQL.</param>
    /// <param name="Files">The files, in the module <c>app</c> where they say none.</param>
    /// <param name="Stays">C# that uses what is still generated.</param>
    /// <param name="Withheld">
    /// A type that must not be generated, where its C# would compile with the key of another entity in it.
    /// </param>
    public sealed record Clash(
        string Between,
        string[] Told,
        string[] Files,
        string Stays,
        string? Withheld = null
    )
    {
        public override string ToString() => Between;
    }
}
