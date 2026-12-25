using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Writing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The one <c>declare</c> of a migration, with its <c>run</c> left for a person: what <c>create</c> cannot write, and
/// every statement that depends on it.
/// </summary>
internal sealed class DeclareBlock
{
    private readonly List<Statement> _statements = [];

    /// <summary>Adds a statement of one line about an entity, written with the name that the block reads it by.</summary>
    /// <param name="module">The module of the entity.</param>
    /// <param name="entity">Its name.</param>
    /// <param name="statement">The statement, given that name.</param>
    public void Add(string module, string entity, Func<string, ChangeLine> statement) =>
        _statements.Add(new Statement(module, entity, statement, []));

    /// <summary>Adds an <c>alter entity</c> with those changes.</summary>
    public void Alter(string module, string entity, IReadOnlyList<ChangeLine> changes) =>
        _statements.Add(new Statement(module, entity, Head: null, changes));

    public void WriteTo(MigrationScript script)
    {
        if (_statements.Count == 0)
        {
            return;
        }

        var module = _statements[0].Module;

        var lines = new List<string>
        {
            "# create cannot write this change. Replace `todo` by the SQL of each database, or leave `run {}`",
            "# if every database already has it (see `migration mark`).",
            "declare {",
        };

        foreach (var statement in _statements)
        {
            lines.AddRange(Lines(module, statement).Select(x => "  " + x));
        }

        lines.AddRange(["} run {", "  todo;", "}"]);
        script.AddVerbatim(module, lines);
    }

    // Names of another module than the one the block stands in are written with theirs.
    private static IEnumerable<string> Lines(string module, Statement statement)
    {
        var name =
            statement.Module == module
                ? statement.Entity
                : $"{statement.Module}.{statement.Entity}";

        return statement.Head is { } head
            ? head(name).Lines
            : statement
                .Changes.SelectMany(x => x.Lines)
                .Select(x => "  " + x)
                .Prepend($"alter entity {name} {{")
                .Append("}");
    }

    // A statement of one line, or an 'alter entity' with its changes.
    private sealed record Statement(
        string Module,
        string Entity,
        Func<string, ChangeLine>? Head,
        IReadOnlyList<ChangeLine> Changes
    );
}
