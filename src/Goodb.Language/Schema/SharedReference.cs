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

        var deferred = (SharedProblem?)null;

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

            var problem = Hold(owner, reference, referred, pair, held);

            if (problem is { HoldsColumns: false })
            {
                return new ResolvedReference(resolution.Plain(reference, key), problem);
            }

            deferred ??= problem;
        }

        var members = ReferredMembers(referred, referredModel, parts);

        if (members is null)
        {
            // The owner holds the same columns with the constraint or without it: only the foreign key needs it.
            deferred = ProblemOf(
                SharedProblemKind.NoUnique,
                reference.Shared[0].Location,
                UniqueToAdd(referred, referredModel, reference)
            ) with
            {
                HoldsColumns = true,
            };

            members =
            [
                .. EntityColumns
                    .KeyNames(referredModel)
                    .Union(reference.Shared.Select(x => x.Part)),
            ];
        }

        var columns = Columns(referred, referredModel, reference, key, members, held);

        if (columns.All(x => x.IsShared))
        {
            return deferred is { Kind: SharedProblemKind.NoUnique }
                ? new ResolvedReference(resolution.Plain(reference, key), deferred)
                : Without(SharedProblemKind.NothingLeft, reference.Shared[0].Location);
        }

        return columns.Count > KeyColumns.MaxColumns
            ? Without(
                SharedProblemKind.Unreadable,
                reference.Shared[0].Location,
                $"it comes to more than {KeyColumns.MaxColumns} columns"
            )
            : new ResolvedReference(columns, deferred);

        ResolvedReference Without(
            SharedProblemKind kind,
            LocationInfo location,
            params string[] said
        ) => new(resolution.Plain(reference, key), ProblemOf(kind, location, said));
    }

    // The members of the primary key, or those of the 'unique' over them and the parts; null without one. One that
    // names them as they are named comes first, and else one that gives their columns, which a composite reference may
    // give in place of the member of a shared part.
    private IReadOnlyList<string>? ReferredMembers(
        TEntity referred,
        EntityModel referredModel,
        HashSet<string> parts
    )
    {
        var key = EntityColumns.KeyNames(referredModel);

        if (SharedTargets.WantedUnique(key, parts) is not { } named)
        {
            return key;
        }

        var uniques = SharedTargets.Uniques(referredModel).Select(x => x.Targets.ToList()).ToList();

        if (uniques.FirstOrDefault(named.SetEquals) is { } asNamed)
        {
            return asNamed;
        }

        var wanted = ColumnsOf(named)!;

        return wanted.SetEquals(ColumnsOf(key)!)
            ? key
            : uniques.FirstOrDefault(x => wanted.SetEquals(ColumnsOf(x)!));

        // A name that is no member gives no column here: it is reported where it is written.
        HashSet<string>? ColumnsOf(IEnumerable<string> members) =>
            UniqueKeys.Columns(members, x => ColumnsOfMember(referred, referredModel, x));
    }

    private string UniqueToAdd(
        TEntity referred,
        EntityModel referredModel,
        ReferenceModel reference
    )
    {
        var key = EntityColumns.KeyNames(referredModel);
        var added = reference.Shared.Select(x => x.Part).Where(x => !key.Contains(x)).ToList();

        // A member that is added may have the column of a part that the key names, which no key says twice.
        var named = added.Concat(key).ToList();

        var columns = TableShapeRules.ColumnNames(
            referredModel,
            named,
            x => resolution.ColumnsOf(referred, x, target(referred, x)).Columns
        );

        var members = named
            .Zip(columns, (name, column) => (name, column))
            .GroupBy(x => x.column, StringComparer.Ordinal)
            .Select(x => x.First().name);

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

        if (pair.Member == reference.Name)
        {
            return UnfitMember(pair, "it is the reference itself");
        }

        if (referredModel.Properties.FirstOrDefault(x => x.Name == pair.Part) is { } part)
        {
            return HoldValue(owner, part, pair, held);
        }

        return
            EntityColumns.ToOne(referredModel).FirstOrDefault(x => x.Name == pair.Part)
                is { } partReference
            ? HoldReference(owner, referred, partReference, pair, held)
            : NoSuchPart(reference, pair);
    }

    // A part that is a value is held by a value member of the same type, which every row has.
    private SharedProblem? HoldValue(
        TEntity owner,
        PropertyModel part,
        SharedPart pair,
        Dictionary<string, ReferenceColumn> held
    )
    {
        if (part.IsNullable || part.IsValueCollection)
        {
            return Unfit($"'{pair.Part}' is optional or a collection, which identifies no row");
        }

        // The part would enter the key of an entity that names the reference in its own.
        if (!GoodbType.From(part.DslType).CanIdentify)
        {
            return Unfit($"'{pair.Part}' is a {part.TypeName}, which identifies no row");
        }

        var member = model(owner).Properties.FirstOrDefault(x => x.Name == pair.Member);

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

        var column = EntityColumns.ValueColumn(part, convention);

        var holding = new ReferenceColumn(
            EntityColumns.ValueColumn(member, convention),
            column,
            part.DslType,
            new EquatableArray<string>([pair.Part]),
            new EquatableArray<string>([pair.Member])
        )
        {
            ColumnType = member.ColumnType,
            CSharp = member.CSharp,
            Holder = pair.Member,
            HolderPath = new EquatableArray<string>([pair.Member]),
        };

        if (Put(held, pair, holding) is { } taken)
        {
            return taken;
        }

        if (member.DslType != part.DslType || !CSharpType.AreSame(member.CSharp, part.CSharp))
        {
            return Unfit(
                $"'{pair.Member}' is a {member.TypeName} and '{pair.Part}' a {part.TypeName}"
            ) with
            {
                HoldsColumns = true,
            };
        }

        return TwoColumnTypes(pair, part.DslType, member.ColumnType, part.ColumnType);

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

        // Without this the part and the member would both have the column of a plain reference, and seem to agree.
        if (resolution.KeyOf(next).Problem == KeyProblem.Cycle)
        {
            return UnfitMember(
                pair,
                $"the key of what '{pair.Member}' refers to is made of itself"
            ) with
            {
                IsCircular = true,
            };
        }

        var partColumns = resolution.ColumnsOf(referred, part, next);
        var memberColumns = resolution.ColumnsOf(owner, member, next);

        // What is wrong with the member is said of it, under its own name.
        if (memberColumns.Problem is { HoldsColumns: false } unheld)
        {
            return UnfitMember(pair, $"the shared parts of '{pair.Member}' cannot be held") with
            {
                IsCircular = unheld.IsCircular,
            };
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
            var shared = new ReferenceColumn(
                holding.Column,
                column.Column,
                holding.DslType,
                new EquatableArray<string>([pair.Part, .. column.Path]),
                holding.Names
            )
            {
                ColumnType = holding.ColumnType,
                CSharp = holding.CSharp,
                PartHolder = column.Holder,
                Holder = holding.Holder ?? pair.Member,
                HolderPath = holding.IsShared
                    ? holding.HolderPath
                    : new EquatableArray<string>([pair.Member, .. holding.Path]),
            };

            if (Put(held, pair, shared) is { } taken)
            {
                return taken;
            }

            if (
                TwoColumnTypes(pair, column.DslType, holding.ColumnType, column.ColumnType) is
                { } problem
            )
            {
                return problem;
            }
        }

        return null;
    }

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
        : EntityColumns.ToOne(declared).FirstOrDefault(x => x.Name == PartName.MemberOf(member))
            is { } part
            ? PartName
                .Named(member, resolution.ColumnsOf(entity, part, target(entity, part)).Columns)
                .Select(x => x.Column)
        : [];

    private static SharedProblem ProblemOf(
        SharedProblemKind kind,
        LocationInfo location,
        params string[] said
    ) => new(kind, location, new EquatableArray<string>(said));

    // 'owner:' and the like on a reference are options of a collection, unless the target has such a member.
    private static SharedProblem NoSuchPart(ReferenceModel reference, SharedPart pair) =>
        CollectionOptions.IsOption(pair.Part)
            ? new SharedProblem(
                SharedProblemKind.CollectionOption,
                pair.Location,
                new EquatableArray<string>([CollectionOptions.RefusalOf(reference.Name)])
            )
            : new SharedProblem(
                SharedProblemKind.UnknownPart,
                pair.Location,
                new EquatableArray<string>([pair.Part])
            );

    // One column of the target is held by one column of the owner, however many parts lead to it.
    private static SharedProblem? Put(
        Dictionary<string, ReferenceColumn> held,
        SharedPart pair,
        ReferenceColumn holding
    )
    {
        if (held.TryGetValue(holding.Referenced, out var there) && there.Column != holding.Column)
        {
            return UnfitMember(
                pair,
                $"'{holding.Referenced}' of the target is held by '{there.Column}' already"
            );
        }

        held[holding.Referenced] = holding;

        return null;
    }

    // One column of the owner holds the part, so both have to be of one type (044).
    private static SharedProblem? TwoColumnTypes(
        SharedPart pair,
        string dslType,
        DatabaseColumnType? ofMember,
        DatabaseColumnType? ofPart
    ) =>
        ofMember == ofPart
            ? null
            : ProblemOf(
                SharedProblemKind.TwoColumnTypes,
                pair.Location,
                $"The column of '{pair.Member}', shared as '{pair.Part}',",
                ofMember?.Sql ?? dslType,
                ofPart?.Sql ?? dslType
            ) with
            {
                HoldsColumns = true,
            };

    private static SharedProblem UnfitMember(SharedPart pair, string why) =>
        new(
            SharedProblemKind.UnfitMember,
            pair.Location,
            new EquatableArray<string>([pair.Part, pair.Member, why])
        );
}

/// <summary>What shared parts that are not all written yet may still refer to.</summary>
internal static class SharedTargets
{
    /// <summary>
    /// The members that a 'unique' has to be over for a foreign key to refer to them; null when the key has every part.
    /// </summary>
    public static HashSet<string>? WantedUnique(
        IReadOnlyList<string> key,
        IReadOnlyCollection<string> parts
    ) => parts.All(key.Contains) ? null : new(key.Concat(parts), StringComparer.Ordinal);

    public static IEnumerable<ConstraintModel> Uniques(EntityModel referred) =>
        referred.Constraints.Where(x => x.Kind == ConstraintKind.Unique);

    /// <summary>
    /// The target as the foreign key would refer to it. While some parts of a wider 'unique' are not written yet, it
    /// stands with one over those that are. Without a 'unique' that names them all it is as it was written, as another
    /// may give their columns, which is for the rule of the keys to say.
    /// </summary>
    public static EntityModel WithUniqueOver(EntityModel referred, IReadOnlyList<string> parts)
    {
        var key = EntityColumns.KeyNames(referred);

        if (WantedUnique(key, parts) is not { } wanted)
        {
            return referred;
        }

        // Some of the parts that a wider one is over may still come.
        if (!Uniques(referred).Any(x => wanted.All(x.Targets.Contains)))
        {
            return referred;
        }

        var narrowed = new ConstraintModel(
            ConstraintKind.Unique,
            default,
            new EquatableArray<string>([.. wanted]),
            Check: null,
            SqlName: null,
            referred.NameLocation!
        );

        return referred with
        {
            Constraints = new EquatableArray<ConstraintModel>([narrowed, .. referred.Constraints]),
        };
    }
}
