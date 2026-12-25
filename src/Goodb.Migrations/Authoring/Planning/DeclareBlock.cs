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
    private readonly List<(
        string Module,
        string? Entity,
        IReadOnlyList<ChangeLine> Lines
    )> _statements = [];

    /// <summary>Adds a statement about an entity of <paramref name="module"/>.</summary>
    public void Add(string module, ChangeLine statement) =>
        _statements.Add((module, null, [statement]));

    /// <summary>Adds an <c>alter entity</c> with those changes.</summary>
    public void Alter(string module, string entity, IReadOnlyList<ChangeLine> changes) =>
        _statements.Add((module, entity, changes));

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
    private static IEnumerable<string> Lines(
        string module,
        (string Module, string? Entity, IReadOnlyList<ChangeLine> Lines) statement
    )
    {
        var changes = statement.Lines.SelectMany(x => x.Lines);

        if (statement.Entity is not { } entity)
        {
            return statement.Module == module
                ? changes
                : changes.Prepend($"module {statement.Module};").Append($"module {module};");
        }

        var name = statement.Module == module ? entity : $"{statement.Module}.{entity}";

        return changes.Select(x => "  " + x).Prepend($"alter entity {name} {{").Append("}");
    }
}
