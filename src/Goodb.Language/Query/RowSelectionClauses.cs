using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>A key of an <c>order by</c>, as it is written and as it was read.</summary>
internal sealed record OrderKey(OrderTerm Term, Operand Value);

/// <summary>
/// Shared translation and validation of <c>order by</c> and <c>skip</c>/<c>take</c> bounds for queries and bounded
/// <c>update</c> mutations.
/// </summary>
internal static class RowSelectionClauses
{
    public static List<SqlOrderExpr> TranslateOrderBy(
        string unitName,
        IEnumerable<OrderTerm> terms,
        UnitScope scope,
        List<DiagnosticInfo> diagnostics
    ) => Ordered(ReadKeys(unitName, terms, scope, diagnostics));

    /// <summary>The keys as the SQL has them: a composite key orders by each of its columns, in the order of the key.</summary>
    public static List<SqlOrderExpr> Ordered(IEnumerable<OrderKey> keys) =>
        [
            .. keys.SelectMany(key =>
                (key.Value.Key?.Parts ?? [key.Value]).Select(x => new SqlOrderExpr(
                    x.Sql,
                    key.Term.Descending,
                    x.Type,
                    x.CanBeNull
                ))
            ),
        ];

    /// <summary>Reads the keys of an <c>order by</c> and reports those that order nothing.</summary>
    public static List<OrderKey> ReadKeys(
        string unitName,
        IEnumerable<OrderTerm> terms,
        UnitScope scope,
        List<DiagnosticInfo> diagnostics
    )
    {
        var translator = new PredicateTranslator(scope);
        var keys = new List<OrderKey>();

        foreach (var term in terms)
        {
            if (translator.ReadWhole(term.Key) is not { } key)
            {
                continue;
            }

            if (!scope.ReadsAnyRow(term.Key) && !term.Key.ReadsCollection)
            {
                scope.Invalid(
                    term.Key.Location,
                    "'order by' takes a value of the row, not a fixed one"
                );
            }
            else if (key.Key is null && !key.Type.IsSortable)
            {
                diagnostics.Add(
                    ValueComparison.Unsortable(
                        unitName,
                        term.Key.Location,
                        key.Member?.Name,
                        key.Type
                    )
                );
            }

            keys.Add(new OrderKey(term, key));
        }

        return keys;
    }

    public static SqlLimit? TranslateBound(
        PageBound bound,
        string keyword,
        UnitScope scope,
        IReadOnlyList<QueryParameter> parameters,
        IReadOnlyList<string> guards,
        List<QueryParameter> nonNegative,
        List<DiagnosticInfo> diagnostics
    )
    {
        if (bound.Parameter is not { } parameter)
        {
            return new SqlLimit(false, 0, bound.Literal, guards);
        }

        if (scope.Unit.Bindings.ContainsKey(parameter.Name))
        {
            scope.Invalid(
                parameter.Location,
                $"'{parameter.Name}' is a 'with' binding; '{keyword}' takes an integer literal or parameter"
            );

            return null;
        }

        var operand = scope.BoundOfPage(parameter, guards);

        if (
            operand?.Sql is not ParamExpr bind
            || scope.RefusesMissingBound(operand, parameter.Location)
        )
        {
            return null;
        }

        var declared = parameters.FirstOrDefault(x => x.Name == parameter.Name);

        if (!operand.Type.IsInteger)
        {
            scope.Invalid(
                parameter.Location,
                $"'{keyword}' takes an integer, and '{parameter.Name}' is {operand.Type.Name}"
            );
        }
        // The generated method refuses a negative number before it runs, which only a number can be asked (045).
        else if (declared is { CSharp: not null } converted)
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.CSharpTypeAsRowCount,
                    parameter.Location,
                    new EquatableArray<string>([keyword, converted.Name, converted.DslType])
                )
            );
        }

        if (declared is not null && nonNegative.All(x => x.Name != parameter.Name))
        {
            nonNegative.Add(declared);
        }

        // Every call that leaves it out would be refused.
        if (declared?.Default is { IsNegative: true, Literal: { } negative })
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.NegativePageBound,
                    negative.Location,
                    new EquatableArray<string>([keyword])
                )
            );
        }

        return new SqlLimit(true, bind.Index, 0, guards);
    }
}
