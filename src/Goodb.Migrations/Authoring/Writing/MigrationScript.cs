using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Goodb.Migrations.Authoring.Writing;

/// <summary>One change of a block, with the lines of comment over it and the one beside it.</summary>
internal sealed record ChangeLine(
    string Code,
    IReadOnlyList<string>? Comments = null,
    string? Aside = null
)
{
    // The column that the comments beside the changes start at.
    private const int AsideColumn = 21;

    public IEnumerable<string> Lines =>
        (Comments ?? [])
            .Select(x => "// " + OneLine(x))
            .Append(Aside is null ? Code : $"{Code.PadRight(AsideColumn)}// {OneLine(Aside)}")
            .Where(x => x.Length > 0);

    /// <summary>A comment ends with its line, so nothing in it may end one.</summary>
    public static string OneLine(string text) => text.ReplaceLineEndings(" ");
}

/// <summary>
/// The text of a migration, statement by statement. A <c>module x;</c> is written wherever the module of the names
/// changes (specs/031: <c>create</c> always writes it).
/// </summary>
internal sealed class MigrationScript
{
    private readonly List<string> _statements = [];

    private string? _module;

    public bool IsEmpty => _statements.Count == 0;

    /// <summary>Adds a statement that names no entity.</summary>
    public void Add(ChangeLine statement) => _statements.Add(string.Join("\n", statement.Lines));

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
    public void AddBlock(
        string module,
        string head,
        IReadOnlyList<ChangeLine> changes,
        IReadOnlyList<string>? comments = null
    )
    {
        Enter(module);

        var lines = (comments ?? [])
            .Select(x => "// " + ChangeLine.OneLine(x))
            .Append(head + " {")
            .Concat(changes.SelectMany(x => x.Lines).Select(x => "  " + x))
            .Append("}");

        _statements.Add(string.Join("\n", lines));
    }

    /// <summary>Adds lines that are written as they are, over entities of <paramref name="module"/>.</summary>
    public void AddVerbatim(string module, IEnumerable<string> lines)
    {
        Enter(module);
        _statements.Add(string.Join("\n", lines));
    }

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

        _statements.Add($"module {module};");
        _module = module;
    }
}
