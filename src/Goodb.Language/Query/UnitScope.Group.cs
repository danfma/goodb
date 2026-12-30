using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Group scope transitions, transactional stage mutation logging, and grouped-shape member resolution (087).</summary>
internal sealed partial class UnitScope
{
    /// <summary>Transitions the current block scope from pre-group rows/lets to the grouped scope of <paramref name="group"/> (087).</summary>
    public void EnterGroup(GroupSymbol group, VisibleNames outerNames)
    {
        _names = outerNames.With(group);
        _openGroupedStage = group.Stage;
    }

    /// <summary>Declares the alias of a grouped-shape row inside <c>from x in g</c> (087).</summary>
    public void Declare(GroupShapeRow row) => _names = _names.With(row);

    /// <summary>Replaces an existing <c>let</c> binding in the current scope (087).</summary>
    public void ReplaceLet(string name, LetSymbol let) => _names = _names.With(name, let);

    /// <summary>
    /// Exports a group aggregate on <paramref name="stage"/> inside the active rollback boundary so speculative reads
    /// undo any newly added export (087).
    /// </summary>
    public string ExportGroupAggregate(
        Stage stage,
        SqlExpr expr,
        GoodbType type,
        string aliasPrefix
    )
    {
        var before = stage.Exports.Count;
        var alias = stage.Export(expr, type, aliasPrefix);

        if (stage.Exports.Count > before)
        {
            _groupMutations.Add(new(stage, GroupStageMutationKind.Exports, before));
        }

        return alias;
    }

    /// <summary>
    /// Appends joins required by a group aggregate to <paramref name="stage"/> inside the active rollback boundary so
    /// speculative reads undo them (087).
    /// </summary>
    public void AddGroupFilterJoins(Stage stage, IReadOnlyList<SqlJoin> joins)
    {
        if (joins.Count == 0)
        {
            return;
        }

        var before = stage.FilterJoins.Count;
        stage.FilterJoins.AddRange(joins);
        _groupMutations.Add(new(stage, GroupStageMutationKind.FilterJoins, before));
    }

    public GroupSymbol? Group(string name) => _names.Group(name);

    public GroupShapeRow? GroupShape(string name) => _names.GroupShape(name);

    public override string? ExampleKeyPart(Expression expression) =>
        expression is NameExpression { Segments.Count: >= 2 } name
        && Group(name.Segments[0].Text) is { } group
        && group.Keys.TryGetValue(name.Segments[1].Text, out var groupKey)
            ? new GroupKeyPathResolver(unit, Diagnostics).ExamplePart(groupKey, name)
            : null;

    /// <summary>
    /// Reads <paramref name="expression"/> as either a scalar value or the key column(s) of a to-one reference,
    /// as used by <c>group … by</c>, <c>group { … }</c>, and <c>count(from … select distinct …)</c> (087).
    /// </summary>
    public Operand? ReadReferenceOrValue(Expression expression)
    {
        if (
            expression.Unwrapped is NameExpression { Segments.Count: > 1 } name
            && Row(name.Segments[0].Text) is { } row
            && ColumnsAlong(row, name.Segments, takesKeyOfOne: true) is { IsReference: true } held
        )
        {
            Say(name.Segments[0], row);

            if (!CheckConditionalAccess(name.Segments, row))
            {
                return null;
            }

            SayMembers(name.Segments, held.Declarations);

            var effective = held.Columns.GroupKeyColumns(held.Entity.Model);

            return Read(
                effective.Count == held.Columns.Count ? held : held with { Columns = effective },
                row,
                name.Location
            );
        }

        return new PredicateTranslator(this).ReadWhole(expression);
    }

    internal bool ReportIfPreGroup(NameSegment segment)
    {
        foreach (var group in _names.Groups.Values.OrderByDescending(x => x.BlockDepth))
        {
            if (group.PreGroupRows.Contains(segment.Text))
            {
                Report(
                    DiagnosticDescriptors.InvalidGroupScopeUse,
                    segment.Location,
                    $"'{segment.Text}' was before 'group'; read it through 'from {segment.Text} in {group.Name}' or make it a key of 'by'"
                );

                return true;
            }

            if (group.PreGroupLets.Contains(segment.Text))
            {
                Report(
                    DiagnosticDescriptors.InvalidGroupScopeUse,
                    segment.Location,
                    $"'{segment.Text}' was declared before 'group'; include it in 'group {{ … }}' to read it from '{group.Name}', or make it a key of 'by'"
                );

                return true;
            }
        }

        return false;
    }

    private Operand? ReadGroupKey(GroupSymbol group, NameExpression name)
    {
        var first = name.Segments[0];
        var keySegment = name.Segments[1];
        unit.Names?.Add(first.Location, first.Text, NameKind.GroupAlias, group.Declaration);

        if (keySegment.IsConditional)
        {
            Report(
                DiagnosticDescriptors.NeedlessConditionalAccess,
                keySegment.Location,
                first.Text,
                keySegment.Text
            );

            return null;
        }

        if (!group.Keys.TryGetValue(keySegment.Text, out var key))
        {
            if (group.HasRowMember(keySegment.Text))
            {
                Report(
                    DiagnosticDescriptors.InvalidGroupScopeUse,
                    keySegment.Location,
                    $"'{keySegment.Text}' is not a key of '{group.Name}'; read members of the grouped rows through 'from x in {group.Name}'"
                );

                return null;
            }

            Report(
                DiagnosticDescriptors.UnknownQueryColumn,
                keySegment.Location,
                unit.Name,
                keySegment.Text,
                $"group '{group.Name}'"
            );

            return null;
        }

        if (name.Segments.Count > 2)
        {
            return new GroupKeyPathResolver(unit, Diagnostics).ReadPart(group, key, name);
        }

        unit.Names?.Add(keySegment.Location, key.Name, key.SymbolKind, key.Declaration);

        return key.Value;
    }

    private bool IsCompositeGroupKeyPath(
        GroupKeySymbol groupKey,
        EquatableArray<NameSegment> segments
    ) => new GroupKeyPathResolver(unit, Diagnostics).IsCompositePath(groupKey, segments);

    private Operand? ReadGroupShapeMember(GroupShapeRow row, NameExpression name)
    {
        var first = name.Segments[0];
        var memberSegment = name.Segments[1];
        unit.Names?.Add(first.Location, first.Text, NameKind.RowAlias, row.Declaration);

        if (memberSegment.IsConditional)
        {
            Report(
                DiagnosticDescriptors.NeedlessConditionalAccess,
                memberSegment.Location,
                first.Text,
                memberSegment.Text
            );

            return null;
        }

        if (!row.Fields.TryGetValue(memberSegment.Text, out var field))
        {
            Report(
                DiagnosticDescriptors.UnknownQueryColumn,
                memberSegment.Location,
                unit.Name,
                memberSegment.Text,
                $"grouped row '{row.Name}'"
            );

            return null;
        }

        if (name.Segments.Count > 2)
        {
            Report(
                DiagnosticDescriptors.InvalidGroupKeyOrRows,
                name.Segments[2].Location,
                $"'{row.Name}.{field.Name}' is a grouped member value, not a joined row; include the member you need in 'group {{ … }}'"
            );

            return null;
        }

        unit.Names?.Add(memberSegment.Location, field.Name, field.SymbolKind, field.Declaration);

        return field.Value;
    }

    private void RollbackGroupMutations(int mark)
    {
        for (var i = _groupMutations.Count - 1; i >= mark; i--)
        {
            var mutation = _groupMutations[i];

            if (mutation.Kind == GroupStageMutationKind.Exports)
            {
                mutation.Stage.Exports.RemoveRange(
                    mutation.PreviousCount,
                    mutation.Stage.Exports.Count - mutation.PreviousCount
                );
            }
            else
            {
                mutation.Stage.FilterJoins.RemoveRange(
                    mutation.PreviousCount,
                    mutation.Stage.FilterJoins.Count - mutation.PreviousCount
                );
            }
        }

        _groupMutations.RemoveRange(mark, _groupMutations.Count - mark);
    }

    private enum GroupStageMutationKind
    {
        Exports,
        FilterJoins,
    }

    private readonly record struct GroupStageMutation(
        Stage Stage,
        GroupStageMutationKind Kind,
        int PreviousCount
    );
}
