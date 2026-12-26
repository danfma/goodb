using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Replay;

/// <summary>The key of a target that is not there, as far as the columns of a kept reference to it say it.</summary>
internal static class KeptKeys
{
    // What names the column of a key of one member, and its type where no column says it.
    private const string PlainName = "id";
    private const string UnknownType = "Uuid";

    /// <summary>
    /// The entity with that key alone: one member for each column of <paramref name="kept"/>, and an <c>id</c> of
    /// which nothing is known without it.
    /// </summary>
    public static EntityModel WithKeyOf(EntityModel target, KeptColumn? kept) =>
        target with
        {
            Properties = new EquatableArray<PropertyModel>([.. MembersOf(kept)]),
            References = new EquatableArray<ReferenceModel>([]),
            Constraints = new EquatableArray<ConstraintModel>([]),
        };

    private static IEnumerable<PropertyModel> MembersOf(KeptColumn? kept) =>
        kept is { More.Count: > 0 }
            ? kept.Parts.Select(x =>
                Member(x.Suffix, x.Type) with
                {
                    NameOverride = x.Referenced,
                    ColumnType = x.ColumnType,
                }
            )
            : [Member(PlainName, kept?.Type ?? UnknownType) with { ColumnType = kept?.ColumnType }];

    private static PropertyModel Member(string name, string type) =>
        new(name, type, type, IsNullable: false, IsPrimary: true, IsConcurrency: false);
}
