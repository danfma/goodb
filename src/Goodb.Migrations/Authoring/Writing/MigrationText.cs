using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Goodb.Migrations.Authoring.Writing;

/// <summary>
/// The text of a migration, statement by statement. A <c>module x</c> is written wherever the module of the names
/// changes (specs/031: <c>create</c> always writes it).
/// </summary>
internal sealed class MigrationText
{
    private readonly List<string> _statements = [];

    private string? _module;

    /// <summary>Adds a statement that names no entity.</summary>
    public void Add(ChangeLine statement) => _statements.Add(string.Join("\n", statement.Lines(0)));

    /// <summary>Adds <c>create module</c>, which is also the module of what follows.</summary>
    public void CreateModule(string module, ChangeLine statement)
    {
        Add(statement);
        _module = module;
    }

    /// <summary>Adds a statement over entities of <paramref name="module"/>.</summary>
    public void Add(string module, ChangeLine statement)
    {
        Enter(module);
        Add(statement);
    }

    /// <summary>Adds <paramref name="head"/> and a block of <paramref name="changes"/>.</summary>
    public void AddBlock(string module, string head, IReadOnlyList<IWrittenLines> changes) =>
        AddVerbatim(module, new IndentedBlock(head + " {", changes).Lines(0));

    /// <summary>Adds lines that are written as they are, over entities of <paramref name="module"/>.</summary>
    public void AddVerbatim(string module, IEnumerable<string> lines)
    {
        Enter(module);
        _statements.Add(string.Join("\n", lines));
    }

    /// <summary>A text of statements with these after its own.</summary>
    public string Following(string text)
    {
        var written = ToString();

        if (written.Length == 0)
        {
            return text;
        }

        return text.Length == 0 ? written : text + "\n" + written;
    }

    /// <summary>
    /// Two texts of statements as one, whose module is not said again where the second goes on in that of the first.
    /// </summary>
    public static string Joined(string first, string second)
    {
        if (first.Length == 0 || second.Length == 0)
        {
            return first + second;
        }

        var module = first.Split('\n').Last(IsScope) + "\n\n";

        return first
            + "\n"
            + (
                second.StartsWith(module, StringComparison.Ordinal)
                    ? second[module.Length..]
                    : second
            );
    }

    private static bool IsScope(string line) =>
        line.StartsWith("module ", StringComparison.Ordinal);

    public override string ToString()
    {
        var text = new StringBuilder();

        foreach (var statement in _statements)
        {
            if (text.Length > 0)
            {
                text.Append('\n');
            }

            text.Append(statement).Append('\n');
        }

        return text.ToString();
    }

    private void Enter(string module)
    {
        if (_module == module)
        {
            return;
        }

        _statements.Add($"module {module}");
        _module = module;
    }
}
