using System.Collections.Generic;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Centralizes grouped <see cref="Stage"/> mutations (hoisted aggregate exports, filter joins, and sealed post-group
/// <c>let</c> redirections) with transactional rollback support across speculative reads (087).
/// </summary>
internal sealed class GroupedStageJournal
{
    private readonly List<Mutation> _mutations = [];

    // Redirects sealed post-group scalar LetSymbols to their exported column across every captured VisibleNames snapshot.
    private readonly Dictionary<LetSymbol, Operand> _sealedLets = new(
        ReferenceIdentity<LetSymbol>.Instance
    );

    /// <summary>Current rollback mark for <see cref="RollbackTo"/>.</summary>
    public int Mark => _mutations.Count;

    /// <summary>Exports an aggregate expression on <paramref name="stage"/> inside the active rollback boundary.</summary>
    public string Export(Stage stage, SqlExpr expr, GoodbType type, string aliasPrefix)
    {
        var before = stage.Exports.Count;
        var alias = stage.Export(expr, type, aliasPrefix);

        if (stage.Exports.Count > before)
        {
            _mutations.Add(new(stage, MutationKind.Exports, before, SealedLet: null));
        }

        return alias;
    }

    /// <summary>Appends joins required by a group aggregate to <paramref name="stage"/> inside the rollback boundary.</summary>
    public void AddFilterJoins(Stage stage, IReadOnlyList<SqlJoin> joins)
    {
        if (joins.Count == 0)
        {
            return;
        }

        var before = stage.FilterJoins.Count;
        stage.AppendFilterJoins(joins);
        _mutations.Add(new(stage, MutationKind.FilterJoins, before, SealedLet: null));
    }

    /// <summary>
    /// Exports a post-group scalar <c>let</c> as a column of <paramref name="stage"/> and records the redirection so
    /// both active scope reads and earlier collection-<c>let</c> snapshots resolve to the exported column.
    /// </summary>
    public void SealLet(Stage stage, string name, LetSymbol symbol, string rootAlias)
    {
        if (
            _sealedLets.ContainsKey(symbol)
            || symbol.Value is not { Key: null, Sql: not ColumnExpr } value
        )
        {
            return;
        }

        var before = stage.Exports.Count;
        var exportName = "__g_" + name;
        stage.ExportNamed(PredicateTranslator.Output(value), value.Type, exportName);
        _sealedLets[symbol] = value.AsColumn(rootAlias, exportName);
        _mutations.Add(new(stage, MutationKind.SealedLet, before, symbol));
    }

    /// <summary>Returns <paramref name="symbol"/> redirected to its exported column when its grouped stage was sealed.</summary>
    public LetSymbol Resolve(LetSymbol symbol) =>
        _sealedLets.TryGetValue(symbol, out var exported)
            ? symbol with
            {
                Value = exported,
            }
            : symbol;

    /// <summary>Undoes every grouped-stage mutation recorded at or after <paramref name="mark"/>.</summary>
    public void RollbackTo(int mark)
    {
        for (var i = _mutations.Count - 1; i >= mark; i--)
        {
            var mutation = _mutations[i];

            switch (mutation.Kind)
            {
                case MutationKind.Exports:
                    mutation.Stage.TruncateExports(mutation.PreviousCount);
                    break;

                case MutationKind.FilterJoins:
                    mutation.Stage.TruncateFilterJoins(mutation.PreviousCount);
                    break;

                case MutationKind.SealedLet:
                    mutation.Stage.TruncateExports(mutation.PreviousCount);
                    _sealedLets.Remove(mutation.SealedLet!);
                    break;
            }
        }

        _mutations.RemoveRange(mark, _mutations.Count - mark);
    }

    private enum MutationKind
    {
        Exports,
        FilterJoins,
        SealedLet,
    }

    private readonly record struct Mutation(
        Stage Stage,
        MutationKind Kind,
        int PreviousCount,
        LetSymbol? SealedLet
    );
}
