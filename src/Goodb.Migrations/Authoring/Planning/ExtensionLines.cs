using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// What <c>create</c> writes of the extensions (043): what the schema declares and the migrations do not give, before
/// everything else, and what left the schema, kept with its <c>drop</c> as a comment.
/// </summary>
internal sealed class ExtensionLines
{
    private static readonly Regex Identifier = new(
        "^[A-Za-z_][A-Za-z0-9_]*$",
        RegexOptions.CultureInvariant
    );

    private readonly IReadOnlyList<ReplayedExtension> _replayed;
    private readonly IReadOnlyList<DatabaseExtension> _declared;

    public ExtensionLines(
        IReadOnlyList<ReplayedExtension> replayed,
        IReadOnlyList<DatabaseExtension> declared
    )
    {
        _replayed = replayed;
        _declared = declared;
    }

    /// <summary>Those that the schema brings, brings back or moves, in the order of their declarations.</summary>
    public IEnumerable<ChangeLine> Declared => _declared.SelectMany(LinesOf);

    /// <summary>Those that left the schema, which stay in the database.</summary>
    public IEnumerable<ChangeLine> Kept =>
        _replayed
            .Where(x => x.KeptSince is null && _declared.All(d => d.Name.Value != x.Name))
            .Select(x => new ChangeLine($"keep {Named(x.Name)};", Aside: $"drop {Named(x.Name)};"));

    private IEnumerable<ChangeLine> LinesOf(DatabaseExtension declared)
    {
        var name = Named(declared.Name);
        var there = _replayed.FirstOrDefault(x => x.Name == declared.Name.Value);
        var schema = DeclarationText.Schema(declared.Schema);

        if (there is null)
        {
            yield return new ChangeLine($"create {name} {schema};");

            yield break;
        }

        if (there.KeptSince is not null)
        {
            yield return new ChangeLine($"restore {name};");
        }

        if (there.Schema != declared.Schema.Value)
        {
            yield return new ChangeLine($"alter {name} {schema};");
        }
    }

    private static string Named(string name) =>
        "postgres::extension " + (Identifier.IsMatch(name) ? name : GoodbqlText.Quoted(name));
}
