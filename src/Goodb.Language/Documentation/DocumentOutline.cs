using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;

namespace Goodb.SourceGeneration.Documentation;

/// <summary>Something that a file declares, with what it holds.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Range">All its text.</param>
/// <param name="Selection">Its name, inside of <paramref name="Range"/>.</param>
/// <param name="Children">The members of an entity, a trait or a record, or the units of a group.</param>
internal sealed record OutlineSymbol(
    string Name,
    NameKind Kind,
    TextSpan Range,
    TextSpan Selection,
    IReadOnlyList<OutlineSymbol> Children
);

/// <summary>What one file declares, as an editor lists it (039).</summary>
internal static class DocumentOutline
{
    public static IReadOnlyList<OutlineSymbol> Of(
        string path,
        string text,
        NamingConvention convention
    )
    {
        var file = FileAlone.Read(path, text, convention);
        file.ReadUnits();

        var declared = file
            .Index.Of(path)
            .Where(x => x.Location == x.Declaration && IsListed(x.Kind))
            .Select(x => new Declared(
                file.Index.Written(x),
                x.Kind,
                file.Index.ExtentOf(x.Location) ?? x.Location.TextSpan,
                x.Location.TextSpan
            ))
            .OrderBy(x => x.Range.Start)
            .ThenByDescending(x => x.Range.Length)
            .ToList();

        var next = 0;

        return HeldBy(declared, ref next, int.MaxValue);
    }

    private static bool IsListed(NameKind kind) =>
        kind
            is NameKind.Module
                or NameKind.Entity
                or NameKind.Trait
                or NameKind.Scalar
                or NameKind.Record
                or NameKind.Alias
                or NameKind.DatabaseFunction
                or NameKind.WrittenFunction
                or NameKind.ComputedMember
                or NameKind.Member
                or NameKind.Rules
                or NameKind.Query
                or NameKind.Mutation
                or NameKind.Group;

    // Those that end by 'end', each with those that its own text holds.
    private static List<OutlineSymbol> HeldBy(List<Declared> declared, ref int next, int end)
    {
        var symbols = new List<OutlineSymbol>();

        // What only starts inside, as after a name that is being typed, is not held.
        while (next < declared.Count && declared[next].Range.End <= end)
        {
            var one = declared[next++];
            var children = HeldBy(declared, ref next, one.Range.End);

            symbols.Add(new OutlineSymbol(one.Name, one.Kind, one.Range, one.Selection, children));
        }

        return symbols;
    }

    private readonly record struct Declared(
        string Name,
        NameKind Kind,
        TextSpan Range,
        TextSpan Selection
    );
}
