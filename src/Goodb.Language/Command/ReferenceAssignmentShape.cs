using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>Outcome of resolving a dotted reference-part assignment target such as <c>b.room.code</c> (086).</summary>
internal sealed record ResolvedReferencePart
{
    public static readonly ResolvedReferencePart Unresolved = new(null, null);

    private ResolvedReferencePart(ReferenceColumn? ownColumn, string? problem)
    {
        OwnColumn = ownColumn;
        Problem = problem;
    }

    public ReferenceColumn? OwnColumn { get; }

    public string? Problem { get; }

    public static ResolvedReferencePart Own(ReferenceColumn column) => new(column, null);

    public static ResolvedReferencePart Invalid(string problem) => new(null, problem);
}

/// <summary>
/// Classifies how a to-one reference and its parts are written in a mutation assignment: all-shared refusal,
/// unshared extra-column refusal, and dotted part-by-part resolution (086).
/// </summary>
internal static class ReferenceAssignmentShape
{
    /// <summary>
    /// Whether <paramref name="reference"/> owns no column of its own on <paramref name="root"/> (either all parts
    /// are explicitly <c>shared</c>, or every column is covered by a shared reference part).
    /// </summary>
    public static bool HasNoOwnColumns(
        CatalogEntity root,
        ReferenceModel reference,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        reference.IsAllShared
        || (
            entities.Target(root, reference) is not null
            && entities.ColumnsOf(root, reference, convention).Own().Count == 0
        );

    /// <summary>
    /// Returns the <c>ORM636</c> message when <paramref name="assignment"/> writes a whole reference that cannot be
    /// assigned as a key (all-shared reference with zero own columns, or an unshared extra key column omitted by a
    /// collapsed primary key type); null otherwise (086).
    /// </summary>
    public static string? UnwritableWholeProblem(
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        Assignment assignment,
        string alias
    )
    {
        if (assignment.IsPartAssignment)
        {
            return null;
        }

        var reference = root.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == assignment.Column
        );

        if (reference is null)
        {
            return null;
        }

        if (entities.Target(root, reference) is null)
        {
            return null;
        }

        if (reference.IsAllShared)
        {
            return AllSharedMessage(reference.Name);
        }

        var all = entities.ColumnsOf(root, reference, convention);
        var own = all.Own();

        if (own.Count == 0)
        {
            return AllSharedMessage(reference.Name);
        }

        if (
            assignment.Value.Kind != CommandValueKind.Null
            && entities.ReferenceKeyOf(root, reference, convention) is { } resolved
        )
        {
            var carried = new HashSet<string>(
                resolved.BoundParts.Select(x => x.Column.Column),
                System.StringComparer.Ordinal
            );

            var uncarried = own.FirstOrDefault(x => !carried.Contains(x.Column));

            if (uncarried is not null)
            {
                var part = string.Join(".", uncarried.Path);

                return $"'{reference.Name}' has own part '{part}' not carried by '{resolved.KeyType.Name}'; "
                    + $"assign by parts ({string.Join(", ", own.Select(x => $"'{alias}.{reference.Name}.{string.Join(".", x.Path)} {assignment.AdvisedOperator} …'"))}) "
                    + $"or share '{part}' with an owner member";
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves a dotted part assignment (<c>alias.ref.part = value</c>) to its single own <see cref="ReferenceColumn"/>,
    /// or returns the <c>ORM636</c> error message explaining why it cannot be assigned (086).
    /// </summary>
    public static ResolvedReferencePart ResolvePart(
        CatalogEntity root,
        ReferenceModel reference,
        EquatableArray<string> partPath,
        EntityCatalog entities,
        NamingConvention convention,
        string alias
    )
    {
        if (entities.Target(root, reference) is null)
        {
            return ResolvedReferencePart.Unresolved;
        }

        var all = entities.ColumnsOf(root, reference, convention);
        var written = string.Join(".", partPath);

        var exact = all.Where(x => x.Path.SequenceEqual(partPath)).ToList();

        if (exact.Count == 1)
        {
            var column = exact[0];

            if (column.IsShared)
            {
                return ResolvedReferencePart.Invalid(
                    $"'{written}' of '{reference.Name}' is shared with '{column.Holder}'; assign '{alias}.{column.Holder}' directly instead"
                );
            }

            return ResolvedReferencePart.Own(column);
        }

        var prefix = all.Where(x =>
                x.Path.Count > partPath.Count && x.Path.Take(partPath.Count).SequenceEqual(partPath)
            )
            .ToList();

        if (prefix.Count > 0)
        {
            var leaves = string.Join(
                ", ",
                prefix
                    .Where(x => !x.IsShared)
                    .Select(x => $"'{alias}.{reference.Name}.{string.Join(".", x.Path)}'")
            );

            var advice =
                leaves.Length > 0
                    ? $"; assign its own leaf parts ({leaves})"
                    : "; all its parts are shared — assign the owner members directly instead";

            return ResolvedReferencePart.Invalid(
                $"'{written}' of '{reference.Name}' spans several columns{advice}"
            );
        }

        return ResolvedReferencePart.Invalid(
            $"'{written}' is not a part of the key of '{reference.Name}'"
        );
    }

    /// <summary>Returns the first own part name of <paramref name="reference"/> for diagnostic suggestions.</summary>
    public static string FirstOwnPartHint(
        CatalogEntity root,
        ReferenceModel reference,
        EntityCatalog entities
    )
    {
        var own = entities.ColumnsOf(root, reference, entities.Naming).Own();

        return own.Count > 0 ? string.Join(".", own[0].Path) : "id";
    }

    /// <summary>Formats the parameter declaration syntax matching <paramref name="resolved"/> for diagnostic suggestions.</summary>
    public static string ParameterSyntax(
        ResolvedCatalogReferenceKey resolved,
        bool isNullable = false
    )
    {
        var nullableSuffix = isNullable ? "?" : string.Empty;

        return resolved.KeyType.IsPrimary
            ? $"{resolved.Target.Model.Name}{nullableSuffix}"
            : $"{resolved.Target.Model.Name}{nullableSuffix} by ({string.Join(", ", resolved.KeyType.UniqueMembers)})";
    }

    private static string AllSharedMessage(string name) =>
        $"'{name}' shares every part of its key and has no column of its own; assign its shared members instead";
}
