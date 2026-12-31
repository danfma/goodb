using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
                mutation q() { delete User u where u.id == 1 returning { u.name } }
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
                group g { mutation q() { delete User u where u.id == 1 returning { u.name } } query q() { from u in User select { u.name } } }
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

    public static IEnumerable<Clash> EveryClash() => Clashes;

    // A file says its module where it is not the one of all others.
    private static string InAModule(string file) =>
        file.StartsWith("module", StringComparison.Ordinal) ? file : "module app\n" + file;

    private static IEnumerable<string> Told(string[] files) =>
        Run(files).Diagnostics.Select(x => x.Id);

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
    public sealed record Clash(string Between, string[] Told, string[] Files, string Stays)
    {
        public override string ToString() => Between;
    }
}
