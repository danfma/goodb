using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Emit;

/// <summary>A member of a type the generator writes, as it was declared.</summary>
/// <param name="Authored">The name as written in GoodbQL.</param>
/// <param name="CSharpName">The name of the C# member.</param>
/// <param name="Location">Where it is declared.</param>
/// <param name="Advice">What to do when the name cannot be used.</param>
internal sealed record DeclaredMember(
    string Authored,
    string CSharpName,
    LocationInfo? Location,
    string Advice
)
{
    /// <summary>
    /// Whether it is a member of an entity that a unit lists. A name that no type can take is then reported at the entity,
    /// and not here. The row of a query that is a source is no entity, and neither is a value that a unit names.
    /// </summary>
    public bool IsOfAnEntity { get; init; }

    /// <summary>What to do when another member has the name, where that is not <see cref="Advice"/>.</summary>
    public string? AdviceWhenRepeated { get; init; }
}

/// <summary>A type the generator writes.</summary>
/// <param name="Name">Its C# name.</param>
/// <param name="Description">What a diagnostic calls it.</param>
internal sealed record GeneratedType(string Name, string Description)
{
    /// <summary>
    /// Whether it is the type of an <c>into</c>, which the user writes: it may have a member that no record can.
    /// </summary>
    public bool IsOfTheUser { get; init; }
}

/// <summary>The one rule for the names the generator writes in C#.</summary>
internal static class GeneratedName
{
    // What a record declares or inherits under a name of its own. An entity is a class, which has some of them, and
    // its members are those of the records that shape it.
    private static readonly HashSet<string> RecordMembers = new(System.StringComparer.Ordinal)
    {
        "Clone",
        "Deconstruct",
        "EqualityContract",
        "Equals",
        "GetHashCode",
        "GetType",
        "MemberwiseClone",
        "PrintMembers",
        "ReferenceEquals",
        "ToString",
    };

    // Contextual keywords that are refused as the name of a type, or read as something else where one is used.
    private static readonly HashSet<string> WordsNoTypeTakes = new(System.StringComparer.Ordinal)
    {
        "extension",
        "file",
        "partial",
        "record",
        "required",
        "scoped",
        "var",
    };

    /// <summary>Whether C# takes the name as that of a type.</summary>
    public static bool CanNameType(string name) =>
        !CSharpLexicalRules.IsReservedKeyword(name) && !WordsNoTypeTakes.Contains(name);

    /// <summary>Whether a member of a generated type can have the name.</summary>
    public static bool CanNameMember(string csharpName) => Problem(csharpName) is null;

    /// <summary>Whether C# has such a name at all: <c>_</c> and <c>_1</c> leave none in PascalCase.</summary>
    public static bool IsIdentifier(string csharpName) =>
        CSharpLexicalRules.IsIdentifier(csharpName);

    /// <summary>
    /// Reports the members of <paramref name="type"/> that C# cannot take: ORM115 for a name that is not available,
    /// ORM028 for two of one name.
    /// </summary>
    /// <param name="type">The type that holds the members.</param>
    /// <param name="members">Its members, in the order they are declared.</param>
    public static IEnumerable<DiagnosticInfo> Check(
        GeneratedType type,
        IEnumerable<DeclaredMember> members
    )
    {
        var declared = new Dictionary<string, string>(System.StringComparer.Ordinal);

        foreach (var member in members)
        {
            var general =
                type.IsOfTheUser && IsIdentifier(member.CSharpName)
                    ? null
                    : Problem(member.CSharpName);

            if (general is not null && member.IsOfAnEntity)
            {
                continue;
            }

            var problem =
                general
                ?? (
                    member.CSharpName == type.Name && !type.IsOfTheUser
                        ? $"a member cannot have the name of '{type.Name}', the type that holds it"
                        : null
                );

            if (problem is not null)
            {
                yield return Report(
                    DiagnosticDescriptors.NameCSharpCannotTake,
                    member.Location,
                    member.Authored,
                    type.Description,
                    problem,
                    member.Advice
                );
            }
            else if (declared.TryGetValue(member.CSharpName, out var first))
            {
                yield return Report(
                    DiagnosticDescriptors.DuplicateMemberName,
                    member.Location,
                    type.Description,
                    first,
                    member.Authored,
                    member.CSharpName,
                    member.AdviceWhenRepeated ?? member.Advice
                );
            }
            else
            {
                declared.Add(member.CSharpName, member.Authored);
            }
        }
    }

    private static string? Problem(string csharpName) =>
        !IsIdentifier(csharpName) ? "it leaves no C# name"
        : RecordMembers.Contains(csharpName)
            ? $"it is '{csharpName}' in C#, which every generated type already uses"
        : null;

    private static DiagnosticInfo Report(
        DiagnosticDescriptor descriptor,
        LocationInfo? location,
        params string[] args
    ) => new(descriptor, location, new EquatableArray<string>(args));
}
