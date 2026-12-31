using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Views;

/// <summary>One member of a view: a value, or a reference, and the columns of its query that hold it.</summary>
/// <param name="Value">The value; null for a reference.</param>
/// <param name="Reference">The reference; null for a value.</param>
/// <param name="Ordinals">Where the columns are in the select list, those of a key in the order of its parts.</param>
internal sealed record ViewMember(
    PropertyModel? Value,
    ReferenceModel? Reference,
    IReadOnlyList<int> Ordinals
);

/// <summary>Reads the members of a view from what its query was planned to select (099).</summary>
internal static class ViewMembers
{
    /// <summary>The members in the order that they are selected, or null after reporting one that is no column.</summary>
    public static IReadOnlyList<ViewMember>? Of(
        QueryModel view,
        ShapePlan shape,
        SelectBlock block,
        List<DiagnosticInfo> problems
    )
    {
        var places = PlacesOf(view);
        var names = shape.Records[0].Members;
        var values = ((Construction)shape.Result).Arguments;
        var members = new List<ViewMember>(names.Count);
        var before = problems.Count;

        for (var i = 0; i < names.Count; i++)
        {
            var name = names[i].Name;
            places.TryGetValue(name, out var place);

            if (MemberOf(name, values[i].Value, block, place) is { } member)
            {
                members.Add(member);
            }
            else
            {
                problems.Add(ViewRules.IsNoColumn(view.Name, name, place));
            }
        }

        return problems.Count == before ? members : null;
    }

    private static ViewMember? MemberOf(
        string name,
        ResultValue value,
        SelectBlock block,
        LocationInfo? place
    )
    {
        var isOptional = value is PresentValue;
        var present = value;

        while (present is PresentValue guarded)
        {
            present = guarded.Value;
        }

        return present switch
        {
            RowRead { Type.IsCollection: false } read => new ViewMember(
                ValueOf(name, read, block, place),
                Reference: null,
                [read.Ordinal]
            ),
            Construction { Key: { } key } held => new ViewMember(
                Value: null,
                ReferenceOf(name, key, isOptional, place),
                [.. held.Arguments.Select(x => ((RowRead)x.Value).Ordinal)]
            ),
            _ => null,
        };
    }

    private static PropertyModel ValueOf(
        string name,
        RowRead read,
        SelectBlock block,
        LocationInfo? place
    ) =>
        new(
            name,
            read.Type.Name,
            read.CSharp?.TypeName ?? read.ClrType,
            read.CanBeNull,
            IsPrimary: false,
            IsConcurrency: false,
            Constraints: new EquatableArray<ConstraintModel>([]),
            NameLocation: place
        )
        {
            CSharp = read.CSharp,
            ColumnType = block.Items[read.Ordinal] is ExpressionItem item
                ? StoredColumn.Of(item.Expr)?.ColumnType
                : null,
        };

    // Its columns are its own, whatever members of the row that it was read from share them.
    private static ReferenceModel ReferenceOf(
        string name,
        SelectedKey key,
        bool isOptional,
        LocationInfo? place
    ) =>
        new(
            name,
            key.Entity.Model.Name,
            ReferenceKind.Ref,
            KeyType: null,
            IsRequired: !isOptional,
            TargetLocation: place ?? key.Entity.Model.NameLocation!,
            NameLocation: place
        )
        {
            TargetModule = key.Entity.Module,
            KeyParts = key.Type.IsPrimary
                ? new EquatableArray<ReferenceByPart>([])
                : new EquatableArray<ReferenceByPart>([
                    .. key.Type.UniqueMembers.Select(x => new ReferenceByPart(
                        x,
                        SharedWith: null,
                        place ?? key.Entity.Model.NameLocation!
                    )),
                ]),
        };

    private static Dictionary<string, LocationInfo?> PlacesOf(QueryModel view)
    {
        var select = view.Body.Select;

        var named = (select.Composition?.Members.Select(x => (x.Name, x.Location)) ?? []).Concat(
            select.Shape?.Nodes.Select(x => (x.Name, x.Location)) ?? []
        );

        return named
            .GroupBy(x => x.Name)
            .ToDictionary(x => x.Key, x => (LocationInfo?)x.First().Location);
    }
}
