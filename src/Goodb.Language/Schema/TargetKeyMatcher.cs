using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Matches the target key parts named in a <c>by (…)</c> reference against the target entity's primary key or
/// unconditional <c>unique</c> constraints, and builds suggestions for <c>ORM352</c> (086).
/// </summary>
internal sealed class TargetKeyMatcher<TEntity>(
    KeyResolution<TEntity> resolution,
    Func<TEntity, ReferenceModel, TEntity?> target,
    NamingConvention convention
)
    where TEntity : class
{
    /// <summary>
    /// Matches <paramref name="wantedColumns"/> against the primary key or an unconditional <c>unique</c> of
    /// <paramref name="referred"/>, returning the matched key's member names in target declaration order (or
    /// <see langword="null"/> when none matches).
    /// </summary>
    public IReadOnlyList<string>? Match(
        TEntity referred,
        EntityModel referredModel,
        HashSet<string> parts,
        HashSet<string> wantedColumns,
        EntityKey key
    )
    {
        var keyMembers = EntityColumns.KeyNames(referredModel);

        if (
            key.Problem == KeyProblem.None
            && wantedColumns.SetEquals(key.Columns.Select(x => x.Column))
        )
        {
            return keyMembers;
        }

        var uniques = UniqueKeys.UniquesOf(referredModel).ToList();

        if (
            uniques.FirstOrDefault(x =>
                parts.SetEquals(x)
                && ColumnsOf(x) is { } namedCols
                && wantedColumns.SetEquals(namedCols)
            ) is
            { } asNamed
        )
        {
            return asNamed;
        }

        return uniques.FirstOrDefault(x =>
            ColumnsOf(x) is { } cols && wantedColumns.SetEquals(cols)
        );

        HashSet<string>? ColumnsOf(IEnumerable<string> members) =>
            UniqueKeys.Columns(members, x => ColumnsOfMember(referred, referredModel, x));
    }

    public bool MatchesPartialUnique(
        TEntity referred,
        EntityModel referredModel,
        HashSet<string> wantedColumns
    ) =>
        referredModel
            .Indexes.Where(x => x.IsUnique)
            .Any(index =>
                UniqueKeys.Columns(
                    index.Members.Select(m => m.Name),
                    x => ColumnsOfMember(referred, referredModel, x)
                )
                    is { } cols
                && wantedColumns.SetEquals(cols)
            );

    public string SuggestUnique(
        TEntity referred,
        EntityModel referredModel,
        ReferenceModel reference
    )
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var members = new List<string>();

        foreach (var name in reference.KeyParts.Select(x => x.Part))
        {
            var partColumns = ColumnsOfMember(referred, referredModel, name).ToList();

            if (partColumns.Count == 0)
            {
                if (seen.Add(name))
                {
                    members.Add(name);
                }

                continue;
            }

            var addsColumn = false;

            foreach (var column in partColumns)
            {
                addsColumn |= seen.Add(column);
            }

            if (addsColumn)
            {
                members.Add(name);
            }
        }

        return members.Count == 1 && PartName.PartOf(members[0]) is null
            ? $"@unique on '{members[0]}'"
            : $"unique({string.Join(", ", members)})";
    }

    public IEnumerable<string> ColumnsOfMember(
        TEntity entity,
        EntityModel declared,
        string member
    ) =>
        declared.Properties.FirstOrDefault(x => x.Name == member) is { } property
            ? [EntityColumns.ValueColumn(property, convention)]
        : EntityColumns.ToOne(declared).FirstOrDefault(x => x.Name == PartName.MemberOf(member))
            is { } part
            ? PartName
                .Named(member, resolution.ColumnsOf(entity, part, target(entity, part)).Columns)
                .Select(x => x.Column)
        : [];
}
