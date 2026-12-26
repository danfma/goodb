using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The columns of a reference that shares members of its owner (040): what is referred to is the key of the target and
/// the members named, in the order of the constraint that holds them, and the members named are held by those of the
/// owner. Of what is wrong, the first thing is said, and the reference has the columns it would have without them.
/// </summary>
internal sealed class SharedReference<TEntity>(
    KeyResolution<TEntity> resolution,
    Func<TEntity, EntityModel> model,
    Func<TEntity, ReferenceModel, TEntity?> target,
    NamingConvention convention
)
    where TEntity : class
{
    public ResolvedReference Resolve(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        EntityKey key
    )
    {
        var referredModel = model(referred);
        var held = new Dictionary<string, ReferenceColumn>(StringComparer.Ordinal);
        var parts = new HashSet<string>(StringComparer.Ordinal);

        foreach (var pair in reference.Shared)
        {
            if (!parts.Add(pair.Part))
            {
                return Without(
                    SharedProblemKind.Unreadable,
                    pair.Location,
                    $"'{pair.Part}' is named twice"
                );
            }

            if (Hold(owner, reference, referred, pair, held) is { } problem)
            {
                return new ResolvedReference(resolution.Plain(reference, key), problem);
            }
        }

        var members = ReferredMembers(referredModel, parts);

        if (members is null)
        {
            return Without(
                SharedProblemKind.NoUnique,
                reference.Shared[0].Location,
                UniqueToAdd(referredModel, reference)
            );
        }

        var columns = Columns(referred, referredModel, reference, key, members, held);

        if (columns.All(x => x.IsShared))
        {
            return Without(SharedProblemKind.NothingLeft, reference.Shared[0].Location);
        }

        return columns.Count > KeyColumns.MaxColumns
            ? Without(
                SharedProblemKind.Unreadable,
                reference.Shared[0].Location,
                $"it comes to more than {KeyColumns.MaxColumns} columns"
            )
            : new ResolvedReference(columns);

        ResolvedReference Without(
            SharedProblemKind kind,
            LocationInfo location,
            params string[] said
        ) =>
            new(
                resolution.Plain(reference, key),
                new SharedProblem(kind, location, new EquatableArray<string>(said))
            );
    }

    // The members of the primary key, or those of the 'unique' over them and the parts; null without one.
    private static IReadOnlyList<string>? ReferredMembers(
        EntityModel referred,
        HashSet<string> parts
    )
    {
        var key = EntityColumns.KeyMemberNames(referred);

        if (parts.All(key.Contains))
        {
            return key;
        }

        var wanted = new HashSet<string>(key.Concat(parts), StringComparer.Ordinal);

        return referred
            .Constraints.FirstOrDefault(x =>
                x.Kind == ConstraintKind.Unique && wanted.SetEquals(x.Targets)
            )
            ?.Targets.ToList();
    }

    private static string UniqueToAdd(EntityModel referred, ReferenceModel reference)
    {
        var key = EntityColumns.KeyMemberNames(referred);
        var members = reference.Shared.Select(x => x.Part).Where(x => !key.Contains(x)).Concat(key);

        return $"@unique({string.Join(", ", members)})";
    }

    // Puts, for each column of the part, the column of the owner that holds it.
    private SharedProblem? Hold(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        SharedPart pair,
        Dictionary<string, ReferenceColumn> held
    )
    {
        var referredModel = model(referred);
        var ownerModel = model(owner);

        if (pair.Member == reference.Name)
        {
            return Unfit("it is the reference itself");
        }

        if (referredModel.Properties.FirstOrDefault(x => x.Name == pair.Part) is { } part)
        {
            if (part.IsNullable || part.IsValueCollection)
            {
                return Unfit($"'{pair.Part}' is optional or a collection, which identifies no row");
            }

            var member = ownerModel.Properties.FirstOrDefault(x => x.Name == pair.Member);

            if (member is null)
            {
                return Unfit($"'{pair.Member}' is no value member of the owner");
            }

            if (member.IsGenerated || member.IsConcurrency)
            {
                return Unfit($"'{pair.Member}' is written by the database or by the schema alone");
            }

            if (member.IsNullable)
            {
                return Unfit(
                    $"'{pair.Member}' is optional, and a row without it would refer to anything"
                );
            }

            if (member.DslType != part.DslType)
            {
                return Unfit(
                    $"'{pair.Member}' is a {member.TypeName} and '{pair.Part}' a {part.TypeName}"
                );
            }

            var column = EntityColumns.ValueColumn(part, convention);

            held[column] = new ReferenceColumn(
                EntityColumns.ValueColumn(member, convention),
                column,
                part.DslType,
                new EquatableArray<string>([pair.Part]),
                new EquatableArray<string>([pair.Member])
            )
            {
                Holder = pair.Member,
                HolderPath = new EquatableArray<string>([pair.Member]),
            };

            return null;
        }

        if (
            EntityColumns.ToOne(referredModel).FirstOrDefault(x => x.Name == pair.Part)
            is not { } partReference
        )
        {
            // 'owner:' and the like on a reference are options of a collection, unless the target has such a member.
            if (CollectionOptions.IsOption(pair.Part))
            {
                return new SharedProblem(
                    SharedProblemKind.CollectionOption,
                    pair.Location,
                    new EquatableArray<string>([CollectionOptions.RefusalOf(reference.Name)])
                );
            }

            return new SharedProblem(
                SharedProblemKind.UnknownPart,
                pair.Location,
                new EquatableArray<string>([pair.Part])
            );
        }

        return HoldReference(owner, referred, partReference, pair, held);

        SharedProblem Unfit(string why) => UnfitMember(pair, why);
    }

    // A part that is a reference is held by a reference to the same entity, column by column of its key.
    private SharedProblem? HoldReference(
        TEntity owner,
        TEntity referred,
        ReferenceModel part,
        SharedPart pair,
        Dictionary<string, ReferenceColumn> held
    )
    {
        var next = target(referred, part);

        if (next is null || !part.IsRequired)
        {
            return UnfitMember(pair, $"'{pair.Part}' is optional or refers to nothing");
        }

        var member = EntityColumns.ToOne(model(owner)).FirstOrDefault(x => x.Name == pair.Member);

        if (member is null || target(owner, member) != next)
        {
            return UnfitMember(
                pair,
                $"'{pair.Member}' is no reference of the owner to the entity that '{pair.Part}' refers to"
            );
        }

        if (!member.IsRequired)
        {
            return UnfitMember(
                pair,
                $"'{pair.Member}' is optional, and a row without it would refer to anything"
            );
        }

        var partColumns = resolution.ColumnsOf(referred, part, next);
        var memberColumns = resolution.ColumnsOf(owner, member, next);

        if (memberColumns.Problem is { } problem)
        {
            return problem;
        }

        foreach (var column in partColumns.Columns)
        {
            var holding = memberColumns.Columns.FirstOrDefault(x =>
                x.Referenced == column.Referenced
            );

            if (holding is null)
            {
                return UnfitMember(
                    pair,
                    $"'{pair.Member}' does not hold what '{pair.Part}' refers to"
                );
            }

            // The column of the part in the table of the target, and that of the member in the table of the owner.
            held[column.Column] = new ReferenceColumn(
                holding.Column,
                column.Column,
                holding.DslType,
                new EquatableArray<string>([pair.Part, .. column.Path]),
                holding.Names
            )
            {
                Holder = holding.Holder ?? pair.Member,
                HolderPath = holding.IsShared
                    ? holding.HolderPath
                    : new EquatableArray<string>([pair.Member, .. holding.Path]),
            };
        }

        return null;
    }

    private static SharedProblem UnfitMember(SharedPart pair, string why) =>
        new(
            SharedProblemKind.UnfitMember,
            pair.Location,
            new EquatableArray<string>([pair.Part, pair.Member, why])
        );

    // The columns of what is referred to, in its order, each held by the owner or else by the reference.
    private IReadOnlyList<ReferenceColumn> Columns(
        TEntity referred,
        EntityModel referredModel,
        ReferenceModel reference,
        EntityKey key,
        IReadOnlyList<string> members,
        Dictionary<string, ReferenceColumn> held
    )
    {
        var referredColumns = members
            .SelectMany(x => ColumnsOfMember(referred, referredModel, x))
            .Distinct();

        return
        [
            .. referredColumns.Select(column =>
                held.TryGetValue(column, out var shared) ? shared : Own(column)
            ),
        ];

        // What no part names is of the primary key.
        ReferenceColumn Own(string column)
        {
            var part = key.Columns.First(x => x.Column == column);

            return key.IsComposite
                ? resolution.OfPart(reference, part)
                : resolution.Plain(reference, key)[0];
        }
    }

    private IEnumerable<string> ColumnsOfMember(
        TEntity entity,
        EntityModel declared,
        string member
    ) =>
        declared.Properties.FirstOrDefault(x => x.Name == member) is { } property
            ? [EntityColumns.ValueColumn(property, convention)]
        : EntityColumns.ToOne(declared).FirstOrDefault(x => x.Name == member) is { } part
            ? resolution.ColumnsOf(entity, part, target(entity, part)).Columns.Select(x => x.Column)
        : [];
}
