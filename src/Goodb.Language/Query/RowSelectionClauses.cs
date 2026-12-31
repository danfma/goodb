using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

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
    )
    {
        var translator = new PredicateTranslator(scope);
        var ordered = new List<SqlOrderExpr>();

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

            // A composite key orders by each of its columns, in the order of the key.
            ordered.AddRange(
                (key.Key?.Parts ?? [key]).Select(x => new SqlOrderExpr(
                    x.Sql,
                    term.Descending,
                    x.Type,
                    x.CanBeNull
                ))
            );
        }

        return ordered;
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

        if (operand?.Sql is not ParamExpr bind || scope.RefusesMissing(operand, parameter.Location))
        {
            return null;
        }

        if (!operand.Type.IsInteger)
        {
            scope.Invalid(
                parameter.Location,
                $"'{keyword}' takes an integer, and '{parameter.Name}' is {operand.Type.Name}"
            );
        }
        // The generated method refuses a negative number before it runs, which only a number can be asked (045).
        else if (
            parameters.FirstOrDefault(x => x.Name == parameter.Name) is
            { CSharp: not null } converted
        )
        {
            diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.CSharpTypeAsRowCount,
                    parameter.Location,
                    new EquatableArray<string>([keyword, converted.Name, converted.DslType])
                )
            );
        }

        if (nonNegative.All(x => x.Name != parameter.Name))
        {
            nonNegative.AddRange(parameters.Where(x => x.Name == parameter.Name));
        }

        // Every call that leaves it out would be refused.
        if (
            parameters.FirstOrDefault(x => x.Name == parameter.Name)?.Default is
            { IsNegative: true, Literal: { } negative }
        )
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
