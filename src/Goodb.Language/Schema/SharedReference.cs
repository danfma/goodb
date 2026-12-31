using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Resolves the columns of a reference with an explicit <c>by (…)</c> key clause (040, 086): the named parts must
/// match the primary key or an unconditional <c>unique</c> of the target (in any order), shared parts are held by
/// compatible members of the owner, and non-shared parts become own columns of the reference.
/// </summary>
internal sealed class SharedReference<TEntity>(
    KeyResolution<TEntity> resolution,
    Func<TEntity, EntityModel> model,
    Func<TEntity, ReferenceModel, TEntity?> target,
    NamingConvention convention
)
    where TEntity : class
{
    private readonly TargetKeyMatcher<TEntity> _matcher = new(resolution, target, convention);

    public ResolvedReference Resolve(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        EntityKey key
    )
    {
        var referredModel = model(referred);
        var held = new Dictionary<string, ReferenceColumn>(StringComparer.Ordinal);
        var own = new Dictionary<string, KeyColumn>(StringComparer.Ordinal);
        var parts = new HashSet<string>(StringComparer.Ordinal);

        var (failure, partProblem) = ResolveParts(
            owner,
            reference,
            referred,
            key,
            parts,
            held,
            own
        );

        if (failure is not null)
        {
            return failure;
        }

        var (members, keyProblem) = MatchTargetKey(
            referred,
            referredModel,
            reference,
            key,
            parts,
            held,
            own
        );

        var columns = Columns(referred, referredModel, reference, key, members, held, own);

        if (columns.Count > KeyColumns.MaxColumns)
        {
            return new ResolvedReference(
                FallbackColumns(reference, key),
                ProblemOf(
                    SharedProblemKind.Unreadable,
                    reference.ByLocation ?? reference.KeyParts[0].Location,
                    $"it comes to more than {KeyColumns.MaxColumns} columns"
                )
            );
        }

        var allSharedProblem =
            columns.Count > 0 && columns.All(x => x.IsShared)
                ? AllSharedProblem(reference, columns)
                : null;

        return new ResolvedReference(columns, partProblem ?? keyProblem ?? allSharedProblem);
    }

    private (ResolvedReference? Failure, SharedProblem? Deferred) ResolveParts(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        EntityKey key,
        HashSet<string> parts,
        Dictionary<string, ReferenceColumn> held,
        Dictionary<string, KeyColumn> own
    )
    {
        var isAllShared = reference.IsAllShared;
        var deferred = (SharedProblem?)null;

        foreach (var item in reference.KeyParts)
        {
            if (!parts.Add(item.Part))
            {
                return (
                    new ResolvedReference(
                        FallbackColumns(reference, key),
                        ProblemOf(
                            SharedProblemKind.Unreadable,
                            item.Location,
                            $"'{item.Part}' is named twice"
                        )
                    ),
                    null
                );
            }

            var problem = WithWayToShare(
                ResolvePart(owner, reference, referred, item, isAllShared, held, own),
                owner,
                reference,
                referred,
                item
            );

            if (problem is { HoldsColumns: false })
            {
                return (new ResolvedReference(FallbackColumns(reference, key), problem), null);
            }

            deferred ??= problem;
        }

        return (null, deferred);
    }

    private (IReadOnlyList<string> Members, SharedProblem? Problem) MatchTargetKey(
        TEntity referred,
        EntityModel referredModel,
        ReferenceModel reference,
        EntityKey key,
        HashSet<string> parts,
        Dictionary<string, ReferenceColumn> held,
        Dictionary<string, KeyColumn> own
    )
    {
        var wantedColumns = new HashSet<string>(held.Keys.Concat(own.Keys), StringComparer.Ordinal);
        var matched = _matcher.Match(referred, referredModel, parts, wantedColumns, key);

        if (matched is not null)
        {
            return (matched, null);
        }

        var isPartial = _matcher.MatchesPartialUnique(referred, referredModel, wantedColumns);
        var rawSuggested = _matcher.SuggestUnique(referred, referredModel, reference);

        var suggested = isPartial
            ? $"{rawSuggested} (a partial 'unique' with 'where:' cannot be referenced)"
            : rawSuggested;

        // The owner holds the same columns with the constraint or without it: only the foreign key needs it.
        var problem = ProblemOf(
            SharedProblemKind.NoUnique,
            reference.ByLocation ?? reference.KeyParts[0].Location,
            suggested
        ) with
        {
            HoldsColumns = true,
        };

        return ([.. reference.KeyParts.Select(x => x.Part)], problem);
    }

    private IReadOnlyList<ReferenceColumn> FallbackColumns(
        ReferenceModel reference,
        EntityKey key
    ) => key.Problem == KeyProblem.None ? resolution.Plain(reference, key) : [];

    // Validates one part in `by (…)`, either holding it via an owner member (shared) or recording its own target column(s).
    private SharedProblem? ResolvePart(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        ReferenceByPart item,
        bool isAllShared,
        Dictionary<string, ReferenceColumn> held,
        Dictionary<string, KeyColumn> own
    )
    {
        var referredModel = model(referred);

        if (item.RefusedAt is { } refusedAt)
        {
            return RefusedPart(owner, reference, referred, item, refusedAt);
        }

        if (item.IsShared && item.SharedWith == reference.Name)
        {
            return UnfitMember(item, "it is the reference itself");
        }

        if (PartName.PartOf(item.Part) is not null)
        {
            return ResolveDottedPart(owner, referred, item, isAllShared, held, own);
        }

        if (referredModel.Properties.FirstOrDefault(x => x.Name == item.Part) is { } property)
        {
            return ResolveValuePart(owner, property, item, isAllShared, held, own);
        }

        if (
            EntityColumns.ToOne(referredModel).FirstOrDefault(x => x.Name == item.Part) is
            { } partReference
        )
        {
            return ResolveReferencePart(
                owner,
                referred,
                partReference,
                item,
                isAllShared,
                held,
                own
            );
        }

        return ProblemOf(SharedProblemKind.UnknownPart, item.Location, item.Part);
    }

    private SharedProblem? ResolveDottedPart(
        TEntity owner,
        TEntity referred,
        ReferenceByPart item,
        bool isAllShared,
        Dictionary<string, ReferenceColumn> held,
        Dictionary<string, KeyColumn> own
    )
    {
        var (part, problem) = ReadDottedPart(referred, item);

        if (part is not { Columns: var named, Reference: var partReference })
        {
            return problem;
        }

        foreach (var column in named)
        {
            if (!GoodbType.From(column.DslType).CanIdentify)
            {
                return UnusablePart(item, $"it is a {column.DslType}, which identifies no row");
            }
        }

        if (item.IsShared)
        {
            if (named.Count != 1)
            {
                return UnfitMember(item, $"'{item.Part}' spans more than one column");
            }

            var targetColumn = named[0];

            return HoldValueColumn(
                owner,
                new TargetColumn(
                    targetColumn.Column,
                    targetColumn.DslType,
                    targetColumn.DslType,
                    targetColumn.ColumnType,
                    targetColumn.Size,
                    targetColumn.CSharp,
                    new EquatableArray<string>([partReference.Name, .. targetColumn.Path])
                ),
                item,
                isAllShared,
                held
            );
        }

        RecordOwnColumns(partReference.Name, named, own);

        return null;
    }

    // What 'ref.part' names in the target, or why no reference can hold it: what is resolved and what is advised read it
    // here alone, so that no message offers what the schema refuses.
    private (DottedPart? Part, SharedProblem? Problem) ReadDottedPart(
        TEntity referred,
        ReferenceByPart item
    )
    {
        var memberName = PartName.MemberOf(item.Part);

        var reference = EntityColumns
            .ToOne(model(referred))
            .FirstOrDefault(x => x.Name == memberName);

        if (reference is null)
        {
            return (null, ProblemOf(SharedProblemKind.UnknownPart, item.Location, item.Part));
        }

        var next = target(referred, reference);

        if (next is null || !reference.IsRequired)
        {
            return (null, UnusablePart(item, "it belongs to an optional or unresolved reference"));
        }

        if (resolution.KeyOf(next).Problem == KeyProblem.Cycle)
        {
            return (null, UnfitOrUnusableCircular(item));
        }

        var resolved = resolution.ColumnsOf(referred, reference, next);

        if (resolved.Problem is { IsCircular: true })
        {
            return (null, UnfitOrUnusableCircular(item));
        }

        var columns = PartName.Named(item.Part, resolved.Columns).ToList();

        return columns.Count == 0
            ? (null, ProblemOf(SharedProblemKind.UnknownPart, item.Location, item.Part))
            : (new DottedPart(reference, next, columns), null);
    }

    // A part of a reference shared in a way that the language does not have, which the parser refused (#144).
    private SharedProblem RefusedPart(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        ReferenceByPart item,
        LocationInfo refusedAt
    ) =>
        WayToShare(owner, reference, referred, item) is { } way
            ? ProblemOf(SharedProblemKind.Unreadable, refusedAt, way.Said)
            : ProblemOf(SharedProblemKind.ToldByParser, refusedAt);

    // To a holder that is no value member, the error adds how the part is shared.
    private SharedProblem? WithWayToShare(
        SharedProblem? problem,
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        ReferenceByPart item
    )
    {
        var members = model(owner);

        if (
            problem is not { Kind: SharedProblemKind.UnfitMember, HoldsColumns: false }
            || !item.IsShared
            || members.Properties.Any(x => x.Name == item.SharedWith)
            || WayToShare(owner, reference, referred, item) is not { } way
            || (!way.IsWhole && EntityColumns.ToOne(members).All(x => x.Name != item.SharedWith))
        )
        {
            return problem;
        }

        return problem with
        {
            Said = new EquatableArray<string>([
                item.Part,
                item.SharedWith!,
                $"{problem.Said[2]}; {way.Said}",
            ]),
        };
    }

    // How 'ref.part' of the target is shared: the whole of 'ref', with a reference of the owner to the same entity that
    // can hold it, or else its value, in a member of the owner. Null where neither would be accepted.
    private SharingWay? WayToShare(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        ReferenceByPart item
    )
    {
        if (
            PartName.PartOf(item.Part) is null
            || ReadDottedPart(referred, item).Part
                is not { Reference: var partReference, Target: var next, Columns: var named }
        )
        {
            return null;
        }

        var others = EntityColumns
            .ToOne(model(owner))
            .Where(x => x.Name != reference.Name && target(owner, x) == next)
            .ToList();

        var forms = others
            .Select(x => WholeForm(owner, reference, referred, partReference, next, item, x))
            .OfType<(string Written, string MarkChange)>()
            .ToList();

        if (forms.Count > 0)
        {
            // A form that changes nothing else is offered alone. The others all need the same change.
            var ready = forms.Where(x => x.MarkChange.Length == 0).ToList();
            var offered = ready.Count > 0 ? ready : forms;
            var written = string.Join(" or ", offered.Select(x => x.Written));

            return new SharingWay(
                $"'{item.Part}' is not shared by itself: write {written}, which shares the whole of '{partReference.Name}'{offered[0].MarkChange}",
                IsWhole: true
            );
        }

        return named is [var column] && GoodbType.From(column.DslType).CanIdentify
            ? ValueMemberWay(owner, reference, referred, next, item, column)
            : null;
    }

    // The form that shares the whole of the part with a reference of the owner; null where that one cannot hold it.
    private (string Written, string MarkChange)? WholeForm(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        ReferenceModel part,
        TEntity next,
        ReferenceByPart item,
        ReferenceModel holder
    )
    {
        var (held, own) = OtherParts(owner, reference, referred, item);
        var whole = item with { Part = part.Name, SharedWith = holder.Name };

        if (
            HoldReference(owner, referred, part, next, whole, reference.IsAllShared, held)
                is not null
            || !IsStillKey(reference, referred, item, part.Name, held, own)
        )
        {
            return null;
        }

        var written =
            holder.Name == part.Name
                ? $"'{part.Name} shared'"
                : $"'{part.Name} shared with {holder.Name}'";

        return (written, MarkChange(reference, item, held.Values.Any(x => x.HolderIsNullable)));
    }

    // Whether the columns are still those of a key of the target once the part gives way to the whole. It cannot be told
    // while another part is refused too.
    private bool IsStillKey(
        ReferenceModel reference,
        TEntity referred,
        ReferenceByPart item,
        string whole,
        Dictionary<string, ReferenceColumn> held,
        Dictionary<string, KeyColumn> own
    )
    {
        var others = reference.KeyParts.Where(x => x.Part != item.Part).ToList();

        if (others.Any(x => x.RefusedAt is not null))
        {
            return true;
        }

        var parts = new HashSet<string>(others.Select(x => x.Part).Append(whole));
        var columns = new HashSet<string>(held.Keys.Concat(own.Keys), StringComparer.Ordinal);
        var key = resolution.KeyOf(referred);

        return _matcher.Match(referred, model(referred), parts, columns, key) is not null;
    }

    // What the other parts of the reference are held by, and what it keeps as its own.
    private (
        Dictionary<string, ReferenceColumn> Held,
        Dictionary<string, KeyColumn> Own
    ) OtherParts(TEntity owner, ReferenceModel reference, TEntity referred, ReferenceByPart item)
    {
        var held = new Dictionary<string, ReferenceColumn>(StringComparer.Ordinal);
        var own = new Dictionary<string, KeyColumn>(StringComparer.Ordinal);

        foreach (var other in reference.KeyParts)
        {
            if (other.Part != item.Part && other.RefusedAt is null)
            {
                ResolvePart(owner, reference, referred, other, reference.IsAllShared, held, own);
            }
        }

        return (held, own);
    }

    // What else to write where every part is shared, as the reference is optional only if a shared member is (ORM630).
    // Nothing is said of '?' while another part is refused too, as what will hold that one is not known.
    private static string MarkChange(
        ReferenceModel reference,
        ReferenceByPart item,
        bool isAnyHolderOptional
    ) =>
        !reference.IsAllShared
        || reference.IsRequired != isAnyHolderOptional
        || reference.KeyParts.Any(x => x.RefusedAt is not null && x.Part != item.Part)
            ? string.Empty
        : reference.IsRequired ? $", and make '{reference.Name}' optional ('{reference.TypeName}?')"
        : $", and remove '?' from '{reference.Name}'";

    private SharingWay? ValueMemberWay(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        TEntity next,
        ReferenceByPart item,
        ReferenceColumn column
    )
    {
        var (held, own) = OtherParts(owner, reference, referred, item);

        // Where another part holds the same column of the target, only what holds it there can hold this one.
        var holder = held.TryGetValue(column.Column, out var there) ? there.Holder : null;
        var wanted = holder ?? item.Part.Replace('.', '_');
        var existing = model(owner).Properties.FirstOrDefault(x => x.Name == wanted);

        var columnName = existing is null
            ? NamingConventions.Resolve(wanted, null, convention)
            : EntityColumns.ValueColumn(existing, convention);

        // Of the other references, those whose own column is the one of the member.
        var onColumn = EntityColumns
            .ToOne(model(owner))
            .Where(x => x.Name != reference.Name)
            .Select(x =>
                (
                    Reference: x,
                    Target: target(owner, x),
                    Column: resolution
                        .ColumnsOf(owner, x, target(owner, x))
                        .Columns.Own()
                        .FirstOrDefault(c => IsSameColumn(c.Column, columnName))
                )
            )
            .Where(x => x.Column is not null)
            .ToList();

        var isOwnColumn = own.Values.Any(x =>
            IsSameColumn(OwnColumn(reference, x, own), columnName)
        );

        var canBeNamed =
            !isOwnColumn
            && (
                existing is not null
                    ? CanHoldValue(existing, column, reference.IsAllShared)
                        && existing.ColumnType == column.ColumnType
                    : IsFreeMember(model(owner), wanted, columnName)
                        && onColumn.All(x =>
                            x.Target == next && x.Column!.Referenced == column.Referenced
                        )
            );

        // No other member can hold a column that is held already.
        if (holder is not null && (existing is null || !canBeNamed))
        {
            return null;
        }

        var way =
            !canBeNamed
                ? $"to share '{item.Part}', hold it in a value member of the owner under a free name: write '{item.Part} shared with <member>'"
            : existing is null
                ? $"to share '{item.Part}', hold it in a value member of the owner: write '{item.Part} shared with {wanted}'"
            : $"to share '{item.Part}', write '{item.Part} shared with {wanted}', a value member that the owner has";

        var isAnyHolderOptional =
            held.Values.Any(x => x.HolderIsNullable)
            || (canBeNamed && existing is { IsNullable: true });

        way += MarkChange(reference, item, isAnyHolderOptional);

        // Only a reference that has the column of the member has to share it: two members cannot come to one column.
        var sharers = canBeNamed
            ? onColumn.Where(x => x.Target == next).Select(x => x.Reference).ToList()
            : [];

        if (sharers.Count == 0)
        {
            return new SharingWay(way, IsWhole: false);
        }

        var names = string.Join(" and ", sharers.Select(x => $"'{x.Name}'"));

        var optional = sharers.All(x => x.IsRequired)
            ? string.Empty
            : $", without '?' on a reference to '{model(next).Name}' that then shares every part";

        return new SharingWay(
            $"{way}, and share '{wanted}' in {names} too{optional}",
            IsWhole: false
        );
    }

    // The column that the reference keeps for a part of its own, which '@column' names where it is the only one.
    private string OwnColumn(
        ReferenceModel reference,
        KeyColumn part,
        Dictionary<string, KeyColumn> own
    ) =>
        own.Count == 1 && reference.NameOverride is not null
            ? EntityColumns.ForeignKeyColumn(reference, convention)
            : resolution.OfPart(reference, part).Column;

    // Whether a new value member of the name takes neither a C# name nor a column that a member has.
    private bool IsFreeMember(EntityModel owner, string name, string column)
    {
        var generated = Naming.ToPascalCase(name);

        return owner
                .Properties.Select(x => x.Name)
                .Concat(owner.References.Select(x => x.Name))
                .All(x => Naming.ToPascalCase(x) != generated)
            && owner.Properties.All(x =>
                !IsSameColumn(EntityColumns.ValueColumn(x, convention), column)
            );
    }

    private static bool IsSameColumn(string first, string second) =>
        SqliteNameComparer.Instance.Equals(
            ConstraintNames.AsStored(first),
            ConstraintNames.AsStored(second)
        );

    private SharedProblem? ResolveValuePart(
        TEntity owner,
        PropertyModel part,
        ReferenceByPart item,
        bool isAllShared,
        Dictionary<string, ReferenceColumn> held,
        Dictionary<string, KeyColumn> own
    )
    {
        if (part.IsNullable || part.IsValueCollection)
        {
            return UnusablePart(item, "it is optional or a collection, which identifies no row");
        }

        if (!GoodbType.From(part.DslType).CanIdentify)
        {
            return UnusablePart(item, $"it is a {part.TypeName}, which identifies no row");
        }

        var column = EntityColumns.ValueColumn(part, convention);

        if (item.IsShared)
        {
            return HoldValueColumn(
                owner,
                new TargetColumn(
                    column,
                    part.DslType,
                    part.TypeName,
                    part.ColumnType,
                    part.Size,
                    part.CSharp,
                    new EquatableArray<string>([item.Part])
                ),
                item,
                isAllShared,
                held
            );
        }

        own[column] = new KeyColumn(
            column,
            part.DslType,
            new EquatableArray<string>([part.Name]),
            new EquatableArray<string>([part.Name])
        )
        {
            ColumnType = part.ColumnType,
            Size = part.Size,
            CSharp = part.CSharp,
        };

        return null;
    }

    private SharedProblem? ResolveReferencePart(
        TEntity owner,
        TEntity referred,
        ReferenceModel part,
        ReferenceByPart item,
        bool isAllShared,
        Dictionary<string, ReferenceColumn> held,
        Dictionary<string, KeyColumn> own
    )
    {
        var next = target(referred, part);

        if (next is null || !part.IsRequired)
        {
            return UnusablePart(item, "it is optional or refers to nothing");
        }

        if (resolution.KeyOf(next).Problem == KeyProblem.Cycle)
        {
            return UnfitOrUnusableCircular(item);
        }

        if (item.IsShared)
        {
            return HoldReference(owner, referred, part, next, item, isAllShared, held);
        }

        var partColumns = resolution.ColumnsOf(referred, part, next);

        if (partColumns.Problem is { IsCircular: true })
        {
            return UnfitOrUnusableCircular(item);
        }

        RecordOwnColumns(part.Name, partColumns.Columns, own);

        return null;
    }

    // A single-column value part (direct property or dotted reference part) is held by a compatible value member of the owner.
    private SharedProblem? HoldValueColumn(
        TEntity owner,
        TargetColumn targetColumn,
        ReferenceByPart item,
        bool isAllShared,
        Dictionary<string, ReferenceColumn> held
    )
    {
        var holderName = item.SharedWith!;
        var member = model(owner).Properties.FirstOrDefault(x => x.Name == holderName);

        if (member is null)
        {
            return UnfitMember(item, $"'{holderName}' is no value member of the owner");
        }

        if (MemberWriteRejection(member, holderName, isAllShared) is { } rejection)
        {
            return UnfitMember(item, rejection);
        }

        var holding = new ReferenceColumn(
            EntityColumns.ValueColumn(member, convention),
            targetColumn.Column,
            targetColumn.DslType,
            targetColumn.Path,
            new EquatableArray<string>([holderName])
        )
        {
            ColumnType = member.ColumnType,
            Size = member.Size,
            CSharp = member.CSharp,
            Holder = holderName,
            HolderPath = new EquatableArray<string>([holderName]),
            HolderIsNullable = member.IsNullable,
        };

        if (Put(held, item, holding) is { } taken)
        {
            return taken;
        }

        if (!MatchesValueType(member, targetColumn.DslType, targetColumn.CSharp))
        {
            return UnfitMember(
                item,
                $"'{holderName}' is a {member.TypeName} and '{item.Part}' a {targetColumn.DisplayType}"
            ) with
            {
                HoldsColumns = true,
            };
        }

        return TwoColumnTypes(
            item,
            targetColumn.DslType,
            member.ColumnType,
            targetColumn.ColumnType
        );
    }

    // A part that is a reference is held by a reference to the same entity, column by column of its key.
    private SharedProblem? HoldReference(
        TEntity owner,
        TEntity referred,
        ReferenceModel part,
        TEntity next,
        ReferenceByPart item,
        bool isAllShared,
        Dictionary<string, ReferenceColumn> held
    )
    {
        var holderName = item.SharedWith!;
        var member = EntityColumns.ToOne(model(owner)).FirstOrDefault(x => x.Name == holderName);

        if (member is null || target(owner, member) != next)
        {
            return UnfitMember(
                item,
                UnfitReferenceHolderReason(
                    owner,
                    referred,
                    part,
                    next,
                    item,
                    isAllShared,
                    holderName
                )
            );
        }

        if (!member.IsRequired && !isAllShared)
        {
            return UnfitMember(
                item,
                $"'{holderName}' is optional, and a row without it would refer to anything"
            );
        }

        var partColumns = resolution.ColumnsOf(referred, part, next);
        var memberColumns = resolution.ColumnsOf(owner, member, next);

        // What is wrong with the member is said of it, under its own name.
        if (memberColumns.Problem is { HoldsColumns: false } unheld)
        {
            return UnfitMember(item, $"the shared parts of '{holderName}' cannot be held") with
            {
                IsCircular = unheld.IsCircular,
            };
        }

        var columnTypeProblem = (SharedProblem?)null;

        foreach (var column in partColumns.Columns)
        {
            var holding = memberColumns.Columns.FirstOrDefault(x =>
                x.Referenced == column.Referenced
            );

            if (holding is null)
            {
                return UnfitMember(
                    item,
                    $"'{holderName}' does not hold what '{item.Part}' refers to"
                );
            }

            var shared = new ReferenceColumn(
                holding.Column,
                column.Column,
                holding.DslType,
                new EquatableArray<string>([item.Part, .. column.Path]),
                holding.Names
            )
            {
                ColumnType = holding.ColumnType,
                Size = holding.Size,
                CSharp = holding.CSharp,
                PartHolder = column.Holder,
                Holder = holding.Holder ?? holderName,
                HolderPath = holding.IsShared
                    ? holding.HolderPath
                    : new EquatableArray<string>([holderName, .. holding.Path]),
                HolderIsNullable = holding.IsShared ? holding.HolderIsNullable : !member.IsRequired,
            };

            if (Put(held, item, shared) is { } taken)
            {
                return taken;
            }

            columnTypeProblem ??= TwoColumnTypes(
                item,
                column.DslType,
                holding.ColumnType,
                column.ColumnType
            );
        }

        return columnTypeProblem;
    }

    private string UnfitReferenceHolderReason(
        TEntity owner,
        TEntity referred,
        ReferenceModel part,
        TEntity next,
        ReferenceByPart item,
        bool isAllShared,
        string holderName
    )
    {
        var baseReason =
            $"'{holderName}' is no reference of the owner to the entity that '{item.Part}' refers to";

        if (
            model(owner).Properties.FirstOrDefault(x => x.Name == holderName) is not { } valueMember
        )
        {
            return baseReason;
        }

        var partColumns = resolution.ColumnsOf(referred, part, next);

        if (partColumns.Problem is { IsCircular: true })
        {
            return baseReason;
        }

        var suggestion = DottedPartSuggestion(
            item.Part,
            valueMember,
            partColumns.Columns,
            isAllShared
        );

        return suggestion is null ? baseReason : $"{baseReason}; {suggestion}";
    }

    // The columns of what is referred to, in the target key's order, each held by the owner or else by the reference.
    private IReadOnlyList<ReferenceColumn> Columns(
        TEntity referred,
        EntityModel referredModel,
        ReferenceModel reference,
        EntityKey key,
        IReadOnlyList<string> members,
        Dictionary<string, ReferenceColumn> held,
        Dictionary<string, KeyColumn> own
    )
    {
        var referredColumns = members
            .SelectMany(x => _matcher.ColumnsOfMember(referred, referredModel, x))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var ownCount = referredColumns.Count(column => !held.ContainsKey(column));

        return
        [
            .. referredColumns.Select(column =>
                held.TryGetValue(column, out var shared) ? shared : Own(column)
            ),
        ];

        ReferenceColumn Own(string column)
        {
            var part = own.TryGetValue(column, out var fromBy)
                ? fromBy
                : key.Columns.First(x => x.Column == column);

            var built = resolution.OfPart(reference, part);

            return ownCount == 1 && reference.NameOverride is not null
                ? built with
                {
                    Column = EntityColumns.ForeignKeyColumn(reference, convention),
                }
                : built;
        }
    }

    private static void RecordOwnColumns(
        string referenceName,
        IReadOnlyList<ReferenceColumn> sourceColumns,
        Dictionary<string, KeyColumn> own
    )
    {
        foreach (var column in sourceColumns)
        {
            if (!own.ContainsKey(column.Column))
            {
                own[column.Column] = new KeyColumn(
                    column.Column,
                    column.DslType,
                    column.IsShared
                        ? column.HolderPath
                        : new EquatableArray<string>([referenceName, .. column.Path]),
                    column.Names
                )
                {
                    ColumnType = column.ColumnType,
                    Size = column.Size,
                    CSharp = column.CSharp,
                };
            }
        }
    }

    private static SharedProblem? AllSharedProblem(
        ReferenceModel reference,
        IReadOnlyList<ReferenceColumn> columns
    )
    {
        var anyOptionalHolder = columns.Any(x => x.HolderIsNullable);

        if (anyOptionalHolder && reference.IsRequired)
        {
            return ProblemOf(
                SharedProblemKind.AllSharedOptionality,
                reference.TargetLocation,
                $"a shared member is optional, so '{reference.Name}' must be optional ('{reference.TypeName}? by (…)'): with any part missing there is no relation"
            ) with
            {
                HoldsColumns = true,
            };
        }

        if (!anyOptionalHolder && !reference.IsRequired)
        {
            return ProblemOf(
                SharedProblemKind.AllSharedOptionality,
                reference.TargetLocation,
                $"every part is shared with a required member, so '{reference.Name}' cannot be optional; remove '?' or make a shared member optional"
            ) with
            {
                HoldsColumns = true,
            };
        }

        if (reference.NameOverride is not null)
        {
            return ProblemOf(
                SharedProblemKind.ColumnOnAllShared,
                reference.NameLocation ?? reference.TargetLocation
            ) with
            {
                HoldsColumns = true,
            };
        }

        return null;
    }

    private static SharedProblem ProblemOf(
        SharedProblemKind kind,
        LocationInfo location,
        params string[] said
    ) => new(kind, location, new EquatableArray<string>(said));

    private static SharedProblem UnusablePart(ReferenceByPart item, string why) =>
        new(
            SharedProblemKind.UnusablePart,
            item.Location,
            new EquatableArray<string>([item.Part, why])
        );

    private static SharedProblem UnfitOrUnusableCircular(ReferenceByPart item) =>
        item.IsShared
            ? UnfitMember(
                item,
                $"the key of what '{item.SharedWith}' refers to is made of itself"
            ) with
            {
                IsCircular = true,
            }
            : UnusablePart(item, "its target key leads back to itself") with
            {
                IsCircular = true,
            };

    // One column of the target is held by one column of the owner, however many parts lead to it.
    private static SharedProblem? Put(
        Dictionary<string, ReferenceColumn> held,
        ReferenceByPart item,
        ReferenceColumn holding
    )
    {
        if (held.TryGetValue(holding.Referenced, out var there) && there.Column != holding.Column)
        {
            return UnfitMember(
                item,
                $"'{holding.Referenced}' of the target is held by '{there.Column}' already"
            );
        }

        held[holding.Referenced] = holding;

        return null;
    }

    // One column of the owner holds the part, so both have to be of one type (044).
    private static SharedProblem? TwoColumnTypes(
        ReferenceByPart item,
        string dslType,
        DatabaseColumnType? ofMember,
        DatabaseColumnType? ofPart
    ) =>
        ofMember == ofPart
            ? null
            : ProblemOf(
                SharedProblemKind.TwoColumnTypes,
                item.SharedLocation ?? item.Location,
                $"The column of '{item.SharedWith}', shared as '{item.Part}',",
                ofMember?.Sql ?? dslType,
                ofPart?.Sql ?? dslType
            ) with
            {
                HoldsColumns = true,
            };

    private static string? MemberWriteRejection(
        PropertyModel member,
        string holderName,
        bool isAllShared
    ) =>
        member.IsGenerated || member.IsConcurrency
            ? $"'{holderName}' is written by the database or by the schema alone"
        : member.IsNullable && !isAllShared
            ? $"'{holderName}' is optional, and a row without it would refer to anything"
        : null;

    private static bool MatchesValueType(
        PropertyModel member,
        string dslType,
        CSharpType? csharp
    ) => member.DslType == dslType && CSharpType.AreSame(member.CSharp, csharp);

    private static bool CanHoldValue(
        PropertyModel member,
        ReferenceColumn column,
        bool isAllShared
    ) =>
        MemberWriteRejection(member, member.Name, isAllShared) is null
        && GoodbType.From(column.DslType).CanIdentify
        && MatchesValueType(member, column.DslType, column.CSharp);

    private static string? DottedPartSuggestion(
        string partName,
        PropertyModel valueMember,
        IReadOnlyList<ReferenceColumn> partColumns,
        bool isAllShared
    )
    {
        var singleParts = PartName.SingleColumnParts(partName, partColumns);

        if (partColumns is [var single] && singleParts is [var dotted])
        {
            return CanHoldValue(valueMember, single, isAllShared)
                ? $"write '{dotted} shared with {valueMember.Name}' to share its value with a plain member"
                : null;
        }

        if (
            partColumns.Count > 1
            && singleParts.Count == partColumns.Count
            && partColumns.Any(x => CanHoldValue(valueMember, x, isAllShared))
        )
        {
            var namedParts = string.Join(", ", singleParts.Select(x => $"'{x}'"));

            return $"to share a part with a plain member, name the parts of '{partName}' individually ({namedParts}) and add 'shared with <member>' to those the owner holds";
        }

        return null;
    }

    private static SharedProblem UnfitMember(ReferenceByPart item, string why) =>
        new(
            SharedProblemKind.UnfitMember,
            item.SharedLocation ?? item.Location,
            new EquatableArray<string>([item.Part, item.SharedWith ?? item.Part, why])
        );

    // The reference of the target that a part with a dot is of, the entity after it, and the columns that the part is.
    private sealed record DottedPart(
        ReferenceModel Reference,
        TEntity Target,
        IReadOnlyList<ReferenceColumn> Columns
    );

    private readonly record struct SharingWay(string Said, bool IsWhole);

    private readonly record struct TargetColumn(
        string Column,
        string DslType,
        string DisplayType,
        DatabaseColumnType? ColumnType,
        TypeSize? Size,
        CSharpType? CSharp,
        EquatableArray<string> Path
    );
}
