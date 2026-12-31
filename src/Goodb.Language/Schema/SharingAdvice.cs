using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What to write in place of a shared part that is refused (#144). The whole of a reference is tried on
/// what resolves it. A value member may not exist yet, so its rules are here, beside those of the resolver: a change of
/// one is a change of both.
/// </summary>
internal sealed class SharingAdvice<TEntity>(
    SharedReference<TEntity> resolver,
    KeyResolution<TEntity> resolution,
    TargetKeyMatcher<TEntity> matcher,
    Func<TEntity, EntityModel> model,
    Func<TEntity, ReferenceModel, TEntity?> target,
    NamingConvention convention
)
    where TEntity : class
{
    // To a holder that is no value member, the error adds how the part is shared.
    public SharedProblem AddedTo(
        SharedProblem problem,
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
    public SharingWay? WayToShare(
        TEntity owner,
        ReferenceModel reference,
        TEntity referred,
        ReferenceByPart item
    )
    {
        if (
            PartName.PartOf(item.Part) is null
            || resolver.ReadDottedPart(referred, item).Part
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
            resolver.HoldReference(owner, referred, part, next, whole, reference.IsAllShared, held)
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

        return matcher.Match(referred, model(referred), parts, columns, key) is not null;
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
                resolver.ResolvePart(
                    owner,
                    reference,
                    referred,
                    other,
                    reference.IsAllShared,
                    held,
                    own
                );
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
                    ? SharedReference<TEntity>.CanHoldValue(existing, column, reference.IsAllShared)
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
}

/// <summary>A way to share a part: what the message says, and whether it shares the whole reference.</summary>
internal readonly record struct SharingWay(string Said, bool IsWhole);
