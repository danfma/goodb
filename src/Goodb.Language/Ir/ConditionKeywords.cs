namespace Goodb.SourceGeneration.Ir;

/// <summary>The words before the conditions of a clause, for the first one that is on and for those after it.</summary>
internal static class ConditionKeywords
{
    public static string Opening(ConditionClause clause) =>
        clause switch
        {
            ConditionClause.Having => " HAVING ",
            ConditionClause.Filter => " FILTER (WHERE ",
            _ => " WHERE ",
        };
}
