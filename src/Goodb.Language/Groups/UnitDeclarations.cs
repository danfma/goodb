using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Groups;

/// <summary>A query or mutation as far as its name goes.</summary>
/// <param name="Group">The group that holds it, or <see langword="null"/> when it is a member of the session.</param>
/// <param name="Name">The authored snake_case name.</param>
/// <param name="IsMutation">Whether it is a mutation, which is written in the class of the commands.</param>
/// <param name="NameLocation">Where it is named.</param>
/// <param name="Records">The names of the records it is given: its result and those nested in it.</param>
internal sealed record UnitDeclaration(
    GroupName? Group,
    string Name,
    bool IsMutation,
    LocationInfo? NameLocation,
    EquatableArray<string> Records
);

/// <summary>
/// The names one file declares, and where: all that the rules across files need, so that an edit that moves none of
/// them reruns none of them.
/// </summary>
/// <param name="ModuleName">The declared module.</param>
/// <param name="FilePath">The file.</param>
/// <param name="Units">Its units, queries first.</param>
internal sealed record UnitDeclarations(
    string ModuleName,
    string FilePath,
    EquatableArray<UnitDeclaration> Units
)
{
    /// <summary>A file with a syntax error emits no unit, so it declares none.</summary>
    public static UnitDeclarations Of(string filePath, UnitParseResult parse)
    {
        var units =
            parse.Diagnostics.Count > 0
                ? []
                : parse
                    .Queries.Select(x => new UnitDeclaration(
                        x.Group,
                        x.Name,
                        IsMutation: false,
                        x.NameLocation,
                        new EquatableArray<string>([.. ResultRecords.Of(x)])
                    ))
                    .Concat(
                        parse.Commands.Select(x => new UnitDeclaration(
                            x.Group,
                            x.Name,
                            IsMutation: true,
                            x.NameLocation,
                            new EquatableArray<string>([.. ResultRecords.Of(x)])
                        ))
                    )
                    .ToArray();

        return new UnitDeclarations(
            parse.ModuleName,
            filePath,
            new EquatableArray<UnitDeclaration>(units)
        );
    }
}
