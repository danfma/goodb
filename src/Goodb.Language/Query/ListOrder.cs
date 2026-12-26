using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// The terms that order the elements of a <c>List</c> (030), over the columns of the element under
/// <paramref name="alias"/>.
/// </summary>
internal sealed class ListOrder(
    CatalogEntity element,
    string alias,
    NamingConvention convention,
    EntityCatalog entities
)
{
    /// <summary>The order the elements of a collection have of their own: that of a <c>List</c>, and no other.</summary>
    /// <remarks><see cref="CollectionRules.CanBeRead"/> has to hold.</remarks>
    public IReadOnlyList<SqlOrderExpr> OwnOrder(ReferenceModel collection) =>
        collection.Kind == ReferenceKind.List ? Declared(collection) : [];

    // Ended by the key of the element, so that no two elements compare as equal.
    private IReadOnlyList<SqlOrderExpr> Declared(ReferenceModel list)
    {
        var members = list.ReadingOrder!;

        var declared = members.SelectMany(x => Terms(x.Name, x.Descending));

        var keys = EntityColumns
            .KeyMemberNames(element.Model)
            .Where(name => members.All(x => x.Name != name))
            .SelectMany(name => Terms(name, descending: false));

        return [.. declared, .. keys];
    }

    // A member of a key may be a reference, whose columns hold the key of its target.
    private IEnumerable<SqlOrderExpr> Terms(string name, bool descending)
    {
        if (element.Model.Properties.FirstOrDefault(x => x.Name == name) is { } property)
        {
            return
            [
                new SqlOrderExpr(
                    new ColumnExpr(
                        alias,
                        EntityColumns.ValueColumn(property, convention),
                        GoodbType.From(property.DslType)
                    )
                    {
                        ColumnType = property.ColumnType,
                    },
                    descending,
                    GoodbType.From(property.DslType),
                    property.IsNullable
                ),
            ];
        }

        var reference = element.Model.References.First(x => x.Name == name);

        var columns = entities.ColumnsOf(element, reference, convention);

        // A shared column orders no row that has no reference.
        var guard = !reference.IsRequired && columns.Any(x => x.IsShared) ? columns.Own()[0] : null;

        return columns.Select(x =>
        {
            var type = GoodbType.From(x.DslType);

            var column = (SqlExpr)
                new ColumnExpr(alias, x.Column, type) { ColumnType = x.ColumnType };

            return new SqlOrderExpr(
                x.IsShared && guard is not null
                    ? new GuardedExpr(
                        new ColumnExpr(alias, guard.Column, GoodbType.From(guard.DslType))
                        {
                            ColumnType = guard.ColumnType,
                        },
                        column
                    )
                    : column,
                descending,
                type,
                !reference.IsRequired
            );
        });
    }
}
