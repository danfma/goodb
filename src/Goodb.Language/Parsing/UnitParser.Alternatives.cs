using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The <c>or where</c> clauses of a query, each another way to pass the filter that they follow (102).</summary>
internal sealed partial class UnitParser
{
    private const string OrWord = "or";

    // 'or' is a word only here, and may be the name of anything elsewhere.
    private bool IsOrWhere() => IsKeyword(OrWord) && Peek().Text == "where";

    // The filter with those that follow it. Null after reporting why there is none.
    private WhereClause? ParseAlternatives(WhereClause first)
    {
        var alternatives = new List<WhereClause>();
        var word = Current;

        ExpectClauseLeftOut("or where");

        while (IsOrWhere())
        {
            _pos += 2;

            if (!ParseWherePredicate(alternatives))
            {
                return null;
            }

            ExpectClauseLeftOut("or where");
        }

        if (alternatives.Count == 0)
        {
            return first;
        }

        var group = alternatives.Prepend(first).ToList();

        // Where the text ends a 'when' may be what is to follow.
        if (group.All(x => x.When.Count == 0) && Current.Kind != TokenKind.EndOfFile)
        {
            _diagnostics.Add(
                Located(
                    DiagnosticDescriptors.AlternativesWithoutWhen,
                    word,
                    string.Join(" || ", group.Select(Joined))
                )
            );
        }

        return first with
        {
            Alternatives = new EquatableArray<WhereClause>([.. alternatives]),
        };
    }

    // A condition as it stands beside '||', which binds tighter than '? :' and '??'.
    private static string Joined(WhereClause clause) =>
        clause.Condition is ChoiceExpression or CoalesceExpression
            ? $"({clause.ConditionText})"
            : clause.ConditionText;
}
