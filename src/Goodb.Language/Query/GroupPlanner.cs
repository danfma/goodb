using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Plans <c>group &lt;rows&gt; by &lt;key&gt;, … into &lt;name&gt;</c> clauses, hoists computed grouping keys, and
/// exports post-group <c>let</c> bindings when a post-group page closes a grouped stage (087).
/// </summary>
internal sealed class GroupPlanner(UnitScope scope, PlanningContext context)
{
    /// <summary>Plans <paramref name="clause"/> in the pre-group scope and transitions the scope to the group scope.</summary>
    public void Plan(
        GroupClause clause,
        QueryStages stages,
        VisibleNames outerNames,
        string rootAlias
    )
    {
        var joins = new List<SqlJoin>();
        var (payload, keys) = ReadPayloadAndKeys(clause, outerNames, stages, joins);

        stages.Current.Steps.AddRange(joins);
        stages.Current.GroupAlias = clause.Alias;

        // Grouping replaces individual row ordering (such as a List's own order) with group keys.
        stages.SourceOrder = [];

        var preGroupRows = scope
            .CurrentNames.Rows.Keys.Where(x => x != clause.Alias && !outerNames.Rows.ContainsKey(x))
            .ToImmutableHashSet(System.StringComparer.Ordinal);

        var preGroupLets = scope
            .CurrentNames.Lets.Keys.Where(x => x != clause.Alias && !outerNames.Lets.ContainsKey(x))
            .ToImmutableHashSet(System.StringComparer.Ordinal);

        var symbol = new GroupSymbol(
            clause.Alias,
            clause.AliasLocation,
            keys,
            payload,
            preGroupRows,
            preGroupLets,
            stages.Current,
            stages,
            rootAlias,
            scope.BlockDepth
        );

        scope.EnterGroup(symbol, outerNames);
        context.Names?.Describe(clause.AliasLocation, DescribeGroup(clause, payload, keys));
    }

    /// <summary>
    /// Exports post-group <c>let</c> bindings as columns of <paramref name="stage"/> when a post-group page closes the
    /// grouped stage (087).
    /// </summary>
    public void SealStage(Stage stage, string rootAlias, VisibleNames outerNames)
    {
        foreach (var entry in scope.CurrentNames.Lets)
        {
            if (outerNames.Lets.ContainsKey(entry.Key))
            {
                continue;
            }

            scope.SealGroupLet(stage, entry.Key, entry.Value, rootAlias);
        }
    }

    private (GroupRowPayload? Payload, Dictionary<string, GroupKeySymbol> Keys) ReadPayloadAndKeys(
        GroupClause clause,
        VisibleNames outerNames,
        QueryStages stages,
        List<SqlJoin> joins
    )
    {
        var savedJoins = scope.Joins;
        scope.Joins = joins;

        try
        {
            var payload = ReadPayload(clause.Rows, outerNames, stages, joins);
            var keys = ReadKeys(clause.Keys, stages, joins);

            return (payload, keys);
        }
        finally
        {
            scope.Joins = savedJoins;
        }
    }

    private GroupRowPayload? ReadPayload(
        GroupedRows rows,
        VisibleNames outerNames,
        QueryStages stages,
        List<SqlJoin> pendingJoins
    )
    {
        if (!rows.IsShape)
        {
            var alias = rows.Alias!;

            if (outerNames.Rows.ContainsKey(alias))
            {
                ReportKeyOrRows(
                    rows.AliasLocation ?? rows.Location,
                    $"'{alias}' is a row of an outer query, not of this query; write 'group <alias>' with a row alias of this query"
                );

                return null;
            }

            if (scope.Row(alias) is not { } row)
            {
                ReportKeyOrRows(
                    rows.AliasLocation ?? rows.Location,
                    $"'{alias}' is not a row alias of this query; write 'group <alias>' or 'group {{ … }}'"
                );

                return null;
            }

            scope.Say(new NameSegment(alias, rows.AliasLocation ?? rows.Location), row);

            return new GroupRowPayload.OfRow(row);
        }

        var fields = new Dictionary<string, GroupFieldSymbol>(System.StringComparer.Ordinal);

        foreach (var member in rows.Members)
        {
            if (
                !IsValidGroupedOperand(
                    member.Value,
                    member.Location,
                    clause: "group",
                    subject: $"'{member.Name}' in 'group {{ … }}'",
                    wholeRowAdvice: alias =>
                        $"name its members in 'group {{ … }}' or write 'group {alias} by …'"
                )
            )
            {
                continue;
            }

            if (scope.ReadReferenceOrValue(member.Value) is not { } value)
            {
                continue;
            }

            // A single-use pre-group 'let' that holds a scalar/existence subquery would otherwise inline into
            // aggregate arguments; hoist it before GROUP BY so group aggregates read a plain column.
            var kept =
                value.Key is null && SqlInspect.ContainsSubquery(value.Sql)
                    ? HoistComputed(value, member.Name, $"__gp{fields.Count}", stages, pendingJoins)
                    : value;

            var (kind, declaration) = ResolveSymbol(member.Location, NameKind.ResultMember);
            fields[member.Name] = new GroupFieldSymbol(member.Name, kept, kind, declaration);

            if (declaration == member.Location)
            {
                context.Names?.Describe(member.Location, kept.TypeDescription);
            }
        }

        return new GroupRowPayload.OfFields(fields);
    }

    private Dictionary<string, GroupKeySymbol> ReadKeys(
        EquatableArray<GroupKey> written,
        QueryStages stages,
        List<SqlJoin> pendingJoins
    )
    {
        var keys = new Dictionary<string, GroupKeySymbol>(System.StringComparer.Ordinal);

        for (var i = 0; i < written.Count; i++)
        {
            var key = written[i];

            if (
                !IsValidGroupedOperand(
                    key.Value,
                    key.Location,
                    clause: "group by",
                    subject: $"grouping key '{key.Name}'",
                    wholeRowAdvice: _ => "name a member of it"
                )
            )
            {
                continue;
            }

            if (scope.ReadReferenceOrValue(key.Value) is not { } operand)
            {
                continue;
            }

            if (operand.Key is null && !operand.Type.CanGroup)
            {
                ReportKeyOrRows(
                    key.Location,
                    $"grouping key '{key.Name}' has type {operand.TypeName}, which cannot be grouped by"
                );

                continue;
            }

            var grouped = HoistIfComputed(operand, key.Name, i, stages, pendingJoins);

            foreach (var part in grouped.Key?.Parts ?? [grouped])
            {
                stages.Current.GroupBy.Add(new SqlGroupExpr(part.Sql, part.Type));
            }

            if (grouped.Key is { PresenceGuards.Count: > 0 } guardedKey)
            {
                foreach (var guard in guardedKey.PresenceGuards)
                {
                    if (!stages.Current.GroupBy.Any(x => Equals(x.Expr, guard)))
                    {
                        stages.Current.GroupBy.Add(new SqlGroupExpr(guard, guard.Stored.Value));
                    }
                }
            }

            var (kind, declaration) = ResolveSymbol(key.NameLocation, NameKind.GroupKey);
            keys[key.Name] = new GroupKeySymbol(key.Name, grouped, kind, declaration);

            if (declaration == key.NameLocation)
            {
                context.Names?.Describe(key.NameLocation, grouped.TypeDescription);
            }
        }

        return keys;
    }

    private bool IsValidGroupedOperand(
        Expression value,
        LocationInfo location,
        string clause,
        string subject,
        System.Func<string, string> wholeRowAdvice
    )
    {
        WhereClauses.RefuseOptional(value, clause, scope, context.Query.DeclaredParameters);

        if (scope.IsCollection(value) || scope.IsValueCollection(value))
        {
            ReportKeyOrRows(location, $"{subject} cannot be a collection");

            return false;
        }

        if (
            value
                .DescendantsAndSelf()
                .Any(x =>
                    x is SubqueryExpression
                    || (x is AggregateCallExpression call && scope.IsRowAggregate(call))
                )
        )
        {
            ReportKeyOrRows(location, $"{subject} cannot be a subquery or aggregate");

            return false;
        }

        if (
            value.Unwrapped is NameExpression { Segments.Count: 1 } single
            && scope.Row(single.Segments[0].Text) is not null
        )
        {
            var alias = single.Segments[0].Text;

            ReportKeyOrRows(
                location,
                $"{subject} cannot be the whole row '{alias}'; {wholeRowAdvice(alias)}"
            );

            return false;
        }

        return true;
    }

    // Non-column expressions (including GuardedExpr parts of optional shared-column composite keys) are computed once
    // before GROUP BY so SELECT, GROUP BY, HAVING, ORDER BY, and post-page seals all reference plain columns.
    private Operand HoistIfComputed(
        Operand operand,
        string keyName,
        int index,
        QueryStages stages,
        List<SqlJoin> pendingJoins
    )
    {
        if (operand.Key is { } composite)
        {
            if (composite.Parts.All(x => Unwrap(x.Sql) is ColumnExpr))
            {
                return composite.ExtraParts.Count == 0
                    ? operand
                    : operand with
                    {
                        Key = composite with { ExtraParts = [] },
                    };
            }

            var hoistedParts = new List<Operand>(composite.Parts.Count);

            for (var p = 0; p < composite.Parts.Count; p++)
            {
                var part = composite.Parts[p];

                hoistedParts.Add(
                    Unwrap(part.Sql) is ColumnExpr partColumn
                        ? part with
                        {
                            Sql = partColumn,
                        }
                        : HoistComputed(
                            part,
                            $"{keyName}_{p}",
                            $"__gk{index}_{p}",
                            stages,
                            pendingJoins
                        )
                );
            }

            return operand with
            {
                Sql = hoistedParts[0].Sql,
                Key = composite with { Parts = hoistedParts, ExtraParts = [] },
            };
        }

        if (Unwrap(operand.Sql) is ColumnExpr column)
        {
            return operand with { Sql = column };
        }

        return HoistComputed(operand, keyName, $"__gk{index}", stages, pendingJoins);
    }

    private Operand HoistComputed(
        Operand operand,
        string columnName,
        string aliasSeed,
        QueryStages stages,
        List<SqlJoin> pendingJoins
    )
    {
        if (pendingJoins.Count > 0)
        {
            stages.Current.Steps.AddRange(pendingJoins);
            pendingJoins.Clear();
        }

        var alias = context.ComputedAlias(aliasSeed);
        scope.DeclareAlias(alias);

        stages.Current.Steps.Add(
            new ComputeJoin(alias, columnName, PredicateTranslator.Output(operand))
            {
                After = [.. stages.Current.Where],
            }
        );

        return operand.AsColumn(alias, columnName);
    }

    private (NameKind Kind, LocationInfo Declaration) ResolveSymbol(
        LocationInfo location,
        NameKind fallbackKind
    ) =>
        context.Names?.StartingAt(location.FilePath, location.TextSpan.Start)
            is { Declaration: { } declaration } existing
            ? (existing.Kind, declaration)
            : (fallbackKind, location);

    private void ReportKeyOrRows(LocationInfo location, string message) =>
        scope.Report(DiagnosticDescriptors.InvalidGroupKeyOrRows, location, message);

    private static SqlExpr Unwrap(SqlExpr expr) =>
        expr is GroupExpr grouped ? Unwrap(grouped.Inner) : expr;

    private static string DescribeGroup(
        GroupClause clause,
        GroupRowPayload? payload,
        IReadOnlyDictionary<string, GroupKeySymbol> keys
    )
    {
        var rowPart =
            payload is GroupRowPayload.OfRow ofRow ? ofRow.Row.Entity.Model.Name
            : clause.Rows.IsShape
                ? "{ " + string.Join(", ", clause.Rows.Members.Select(x => x.Name)) + " }"
            : clause.Rows.Alias ?? "rows";

        var keyList = string.Join(
            ", ",
            keys.Values.Select(x => $"{x.Name}: {x.Value.TypeDescription}")
        );

        return $"group of {rowPart} by ({keyList})";
    }
}
