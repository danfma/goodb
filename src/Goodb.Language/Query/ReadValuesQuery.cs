using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// A collection of values that an entity holds (047) as the query in parentheses that it stands for: the value of each
/// element, or its key, told apart where the collection is a <c>Set</c>. What asks about collections and queries then
/// asks about it too.
/// </summary>
internal static class ReadValuesQuery
{
    /// <summary>What starts a name that no unit writes.</summary>
    public const char Hidden = '$';

    /// <param name="path">The path that names the collection.</param>
    /// <param name="collection">The collection.</param>
    /// <param name="member">The member of an element that is read.</param>
    public static SubqueryExpression Of(
        NameExpression path,
        ReferenceModel collection,
        string member
    )
    {
        var row = Hidden + collection.Name;

        var value = new NameExpression(
            new EquatableArray<NameSegment>([
                new NameSegment(row, path.Location),
                new NameSegment(member, path.Location),
            ]),
            path.Location
        );

        var select = new SelectModel(
            new EquatableArray<SelectedMember>([]),
            Value: value,
            Distinct: collection.Kind == ReferenceKind.Set
        );

        var block = new QueryBlockModel(
            row,
            string.Empty,
            path.Segments,
            new EquatableArray<QueryClause>([]),
            select,
            path.Location
        );

        return new SubqueryExpression(block, path.Location);
    }
}
