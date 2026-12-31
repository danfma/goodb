using System.Collections.Generic;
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

    public MigrationText() { }

    /// <summary>A text that goes on after <paramref name="before"/>, in the module that it ends in.</summary>
    public MigrationText(WrittenStatements before)
    {
        if (before.Text.Length > 0)
        {
            _statements.Add(before.Text.TrimEnd('\n'));
        }

        _module = before.Module;
    }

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

    /// <summary>Statements with these after their own, which say their module again.</summary>
    public WrittenStatements Following(WrittenStatements before)
    {
        var written = Written();

        if (written.Text.Length == 0)
        {
            return before;
        }

        return before.Text.Length == 0
            ? written
            : written with
            {
                Text = before.Text + "\n" + written.Text,
            };
    }

    /// <summary>What is written, for a text that goes on after it.</summary>
    public WrittenStatements Written() => new(ToString(), _module);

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
