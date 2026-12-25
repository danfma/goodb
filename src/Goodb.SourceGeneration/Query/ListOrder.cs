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
    /// <summary>
    /// The order <paramref name="list"/> declares, ended by the key of the element so that no two elements compare as
    /// equal. <see cref="CollectionRules.CanBeRead"/> has to hold.
    /// </summary>
    public IReadOnlyList<SqlOrderExpr> Of(ReferenceModel list)
    {
        // 'index:' is the order by its member, ascending.
        IReadOnlyList<OrderMember> members = list.Index is { } index
            ? [new OrderMember(index.Member, Descending: false)]
            : [.. list.Order!.Members];

        var declared = members.Select(x => Term(x.Name, x.Descending));

        var keys = EntityColumns
            .KeyMemberNames(element.Model)
            .Where(name => members.All(x => x.Name != name))
            .Select(name => Term(name, descending: false));

        return [.. declared, .. keys];
    }

    // A member of a key may be a reference, whose column holds the key of its target.
    private SqlOrderExpr Term(string name, bool descending)
    {
        if (element.Model.Properties.FirstOrDefault(x => x.Name == name) is { } property)
        {
            return new SqlOrderExpr(
                new ColumnExpr(
                    alias,
                    EntityColumns.ValueColumn(property, convention),
                    GoodbType.From(property.DslType)
                ),
                descending,
                GoodbType.From(property.DslType),
                property.IsNullable
            );
        }

        var reference = element.Model.References.First(x => x.Name == name);

        var keyType = GoodbType.From(entities.Target(element, reference)!.KeyType);

        return new SqlOrderExpr(
            new ColumnExpr(alias, EntityColumns.ForeignKeyColumn(reference, convention), keyType),
            descending,
            keyType,
            !reference.IsRequired
        );
    }
}
