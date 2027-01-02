using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration;

/// <summary>
/// A word that begins a declaration is a name anywhere else, whatever clause follows it: a unit that has it is taken as
/// the same unit with another name is. No look ahead of the completion runs here, which is what this holds.
/// </summary>
public sealed class UnitWordNameTests
{
    private const string AnotherName = "wanted";

    private static readonly string[] Words =
    [
        "query",
        "mutation",
        "stream",
        "command",
        "function",
        "view",
        "entity",
        "abstract",
        "external",
        "scalar",
        "trait",
        "alias",
        "session",
        "record",
        "group",
        "module",
        "extension",
    ];

    private static readonly string[] Clauses =
    [
        "where (b.id > 0) select { b.id }",
        "order by (b.id) select { b.id }",
        "order by b.id select { b.id }",
        "select { b.id }",
        "select (b.id)",
    ];

    // '#' is the name, and '~' the clauses after it. The name of a group has a rule of its own, which reserves these words.
    [Test]
    [Arguments("query q(#: Int) { from b in Basket where b.id == # ~ }")]
    [Arguments(
        "query q(#: Int) { let p = (from b in Basket where b.id == # ~) from x in p select x }"
    )]
    [Arguments("query q(#: Int) { from x in (from b in Basket where b.id == # ~) select x }")]
    [Arguments(
        "query q(#: Int) { from s in Basket select { s.id; n = count(from b in Basket where b.id == # ~) } }"
    )]
    [Arguments("query q() { from b in Basket let # = b.id + 1 where b.id == # ~ }")]
    [Arguments(
        "query q() { let p = (from b in Basket let # = b.id + 1 where b.id == # ~) from x in p select x }"
    )]
    [Arguments("query q() { let # = (from b in Basket select { b.id }) from b in # ~ }")]
    [Arguments("query q() { from b in Basket join # in Basket on b.id == #.id ~ }")]
    [Arguments(
        "query q() { let p = (from b in Basket join # in Basket on b.id == #.id ~) from x in p select x }"
    )]
    [Arguments("query q() { from b in Basket where b.id == b.# ~ }")]
    [Arguments("query q() { let p = (from b in Basket where b.id == b.# ~) from x in p select x }")]
    [Arguments(
        "query q() { let p = (from b in Basket select { b.id })\n let r = (from b in Basket where b.id == b.# ~)\n from x in (p also r) select x }"
    )]
    public async Task It_is_a_name_before_any_clause(string unit)
    {
        var taken = Clauses
            .SelectMany(clause => new[] { clause, "\n" + clause })
            .Where(clause => ErrorsOf(unit, clause, AnotherName).Count == 0)
            .ToList();

        var refused = taken.SelectMany(clause =>
            WordsOf(unit)
                .SelectMany(word =>
                    ErrorsOf(unit, clause, word).Select(error => $"{word} {clause.Trim()}: {error}")
                )
        );

        await Assert.That(taken).IsNotEmpty();
        await Assert.That(string.Join("\n", refused)).IsEqualTo(string.Empty);
    }

    // 'session.' starts a name of the language (105), so only a member may have that name.
    private static IEnumerable<string> WordsOf(string unit) =>
        unit.Contains("b.#") ? Words : Words.Where(x => x != "session");

    private static List<string> ErrorsOf(string unit, string clause, string name)
    {
        var text = $$"""
            module shop
            entity Basket { id: Int @primary; {{name}}: Int; kin: Basket }
            {{unit.Replace("~", clause).Replace("#", name)}}
            query after() { from b in Basket select b }
            """;

        return
        [
            .. ProjectCheck
                .Run([new ProjectFile("/sample/a.goql", text)], RepositoryProjects.Settings)
                .Diagnostics.Where(x => x.IsError)
                .Select(x => $"{x.Descriptor.Id} {x.Message}"),
        ];
    }
}
