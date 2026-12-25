using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The one <c>declare</c> of a migration, with its <c>run</c> left for a person: what <c>create</c> cannot write, and
/// every statement that depends on it.
/// </summary>
internal sealed class DeclareBlock
{
    private readonly List<Statement> _statements = [];

    /// <summary>Adds a statement of one line about an entity, written with the name that the block reads it by.</summary>
    /// <param name="entity">The entity.</param>
    /// <param name="statement">The statement, given that name.</param>
    public void Add(QualifiedEntityName entity, Func<string, ChangeLine> statement) =>
        _statements.Add(new Statement(entity, name => statement(name).Lines));

    /// <summary>Adds an <c>alter entity</c> with those changes.</summary>
    public void Alter(QualifiedEntityName entity, IReadOnlyList<ChangeLine> changes) =>
        Block(entity, name => $"alter entity {name}", changes);

    /// <summary>Adds a statement over an entity that has a block.</summary>
    /// <param name="entity">The entity.</param>
    /// <param name="head">What stands before the block, given the name that the block reads the entity by.</param>
    /// <param name="changes">What the block holds.</param>
    public void Block(
        QualifiedEntityName entity,
        Func<string, string> head,
        IReadOnlyList<ChangeLine> changes
    ) =>
        _statements.Add(
            new Statement(
                entity,
                name =>
                    changes
                        .SelectMany(x => x.Lines)
                        .Select(x => "  " + x)
                        .Prepend(head(name) + " {")
                        .Append("}")
            )
        );

    public void WriteTo(MigrationText migration)
    {
        if (_statements.Count == 0)
        {
            return;
        }

        var module = _statements[0].Entity.Module;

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
        migration.AddVerbatim(module, lines);
    }

    // Names of another module than the one the block stands in are written with theirs.
    private static IEnumerable<string> Lines(string module, Statement statement)
    {
        var name =
            statement.Entity.Module == module
                ? statement.Entity.Entity
                : statement.Entity.ToString();

        return statement.Lines(name);
    }

    private sealed record Statement(
        QualifiedEntityName Entity,
        Func<string, IEnumerable<string>> Lines
    );
}
