using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>A row that a unit reads beside others: that of its source, or of a <c>join</c> (114).</summary>
/// <param name="Alias">Its alias in the statement.</param>
/// <param name="Entity">What it is of, or null where nothing tells it apart, as the row of several queries.</param>
internal sealed record ReadRow(string Alias, CatalogEntity? Entity)
{
    /// <summary>The condition of the <c>join</c> that adds it; null for the row of the source.</summary>
    public SqlExpr? On { get; init; }

    /// <summary>Whether the row is there without one that meets <see cref="On"/>.</summary>
    public bool IsLeft { get; init; }
}

/// <summary>Why a unit may give more than one row, for the message that says so (114).</summary>
/// <param name="Rows">What there may be several of.</param>
/// <param name="Advice">What to write for there to be one.</param>
internal sealed record SeveralRows(string Rows, string Advice)
{
    /// <summary>ORM707 at the word <c>one</c>.</summary>
    /// <param name="one">Where the word is.</param>
    /// <param name="unit">What may give them, as <c>Query 'orders'</c>.</param>
    public DiagnosticInfo At(LocationInfo one, string unit) =>
        new(
            DiagnosticDescriptors.OneWithoutProof,
            one,
            new EquatableArray<string>([unit, Rows, Advice])
        );
}

/// <summary>
/// Whether a unit gives one row at most (114), read from its conditions as they were translated: a <c>take 1</c>, or a key
/// of each row that it reads, held to values that are not of the same row. What is in doubt is no proof. An instance
/// proves one unit: what it learnt of one says nothing of another.
/// </summary>
/// <param name="entities">The entities of the unit.</param>
/// <param name="convention">How the project names its columns.</param>
/// <param name="binds">What the numbered parameters of the conditions are.</param>
/// <param name="around">The aliases of the rows around a query in parentheses, each of which is one row to it.</param>
internal sealed class OneRowProof(
    EntityCatalog entities,
    NamingConvention convention,
    IReadOnlyList<SqlBind> binds,
    IEnumerable<string> around
)
{
    private readonly HashSet<string> _held = new(around);

    private readonly List<Fact> _facts = [];

    private readonly List<Equality> _equalities = [];

    private readonly Dictionary<(string Alias, string Name), SqlExpr> _computed = [];

    private string _root = string.Empty;

    /// <summary>Why a query may give several rows, or null where it gives one at most.</summary>
    /// <param name="stages">Its clauses.</param>
    /// <param name="source">The row of its source.</param>
    public SeveralRows? OfQuery(QueryStages stages, ReadRow source)
    {
        _root = source.Alias;
        var all = stages.InOrder.ToList();
        var page = all.FindLastIndex(x => x.Take is { } take && IsOne(take));
        var unheld = new List<ReadRow>();

        // What 'take 1' leaves is one row of whatever was read before it.
        if (page >= 0)
        {
            foreach (var stage in all.Take(page + 1))
            {
                HoldAliases(stage);
            }

            _held.Add(source.Alias);
        }
        else if (stages.HasGroup)
        {
            return new SeveralRows("groups", WithoutKey("a group"));
        }
        else
        {
            unheld.Add(source);
        }

        foreach (var stage in all.Skip(page + 1))
        {
            // The groups of one row are one.
            Read(stage);
            unheld.AddRange(stage.JoinedRows);
        }

        var steps = JoinsToOtherRows(all.Skip(page + 1), unheld);

        return FirstUnheld(unheld, steps) is { } several ? Said(several, source, true) : null;
    }

    /// <summary>
    /// The first row that rows equal in every one of <paramref name="keys"/> may differ in (122), or null where they are one
    /// row at most, so that the keys leave no two rows in one place.
    /// </summary>
    /// <param name="stages">The clauses up to the order, none of which makes groups.</param>
    /// <param name="source">The row of the source.</param>
    /// <param name="keys">What the rows are ordered by, each with a value.</param>
    public ReadRow? ToldApartByNone(
        IReadOnlyList<Stage> stages,
        ReadRow source,
        IEnumerable<SqlExpr> keys
    )
    {
        _root = source.Alias;

        foreach (var stage in stages)
        {
            Read(stage);
        }

        // Rows in one place have the same value there, whichever it is.
        foreach (var key in keys)
        {
            _equalities.Add(new Equality(Bare(Compared(key)), new OneExpr(GoodbType.Int), null));
        }

        var rows = stages.SelectMany(x => x.JoinedRows).Prepend(source).ToList();

        return FirstUnheld(rows, JoinsToOtherRows(stages, rows));
    }

    /// <summary>Why an <c>update</c> or a <c>delete</c> may change several rows, or null where it changes one at most.</summary>
    /// <param name="row">The row that is changed.</param>
    /// <param name="conditions">Those of its <c>where</c>, all of which apply.</param>
    /// <param name="take">Its <c>take</c>, or null.</param>
    /// <param name="takesPage">Whether the statement may have a <c>take</c>.</param>
    public SeveralRows? OfWrite(
        ReadRow row,
        IReadOnlyList<SqlExpr> conditions,
        SqlLimit? take,
        bool takesPage
    )
    {
        _root = row.Alias;

        if (take is not null && IsOne(take))
        {
            return null;
        }

        Learn(conditions, of: null);

        return FirstUnheld([row], []) is { } several ? Said(several, row, takesPage) : null;
    }

    private static bool IsOne(SqlLimit take) =>
        take is { IsParameter: false, Literal: 1, Guards.Count: 0 };

    private void HoldAliases(Stage stage)
    {
        _held.UnionWith(stage.JoinedRows.Select(x => x.Alias));

        _held.UnionWith(
            stage
                .Steps.Concat(stage.FilterJoins)
                .Concat(stage.OrderJoins)
                .Select(QueryStages.AliasOf)
        );
    }

    private void Read(Stage stage)
    {
        foreach (var computed in stage.Steps.Concat(stage.FilterJoins).OfType<ComputeJoin>())
        {
            _computed[(computed.Alias, computed.Name)] = Compared(computed.Value);
        }

        Learn(stage.Conditions, of: null);

        foreach (var joined in stage.JoinedRows)
        {
            // The rows that a 'left join' finds nothing for are there all the same.
            Learn([joined.On!], of: joined.IsLeft ? joined.Alias : null);
        }
    }

    // Under '||', '!' or a 'when' a row need not meet a comparison, so nothing but '&&' is walked into.
    private void Learn(IEnumerable<SqlExpr> conditions, string? of)
    {
        foreach (var condition in conditions.SelectMany(KeyOfRows.Conjuncts))
        {
            // A query that has to find a row meets its conditions with it.
            if (condition is ExistsExpr exists)
            {
                Learn(exists.Conditions, of);

                continue;
            }

            var compared = Compared(condition);
            _facts.Add(new Fact(compared, of));

            if (compared is ComparisonExpr { Operator: ComparisonOperator.Equal } equal)
            {
                _equalities.Add(new Equality(Bare(equal.Left), equal.Right, of));
                _equalities.Add(new Equality(Bare(equal.Right), equal.Left, of));
            }
            else if (compared is IsNullExpr { Negated: false } missing)
            {
                // A part of an optional reference is also missing where its column has a value and the reference is not
                // there, so this says nothing of the column.
                _equalities.Add(new Equality(missing.Operand, new NullExpr(), of));
            }
        }
    }

    // Each row that is held may hold another one, until nothing more does. The first that is not is the one to tell of.
    private ReadRow? FirstUnheld(List<ReadRow> rows, List<SqlJoin> steps)
    {
        var left = rows.Select(x => (Row: x, Keys: KeysOf(x))).ToList();
        var references = steps.ToList();

        while (left.Count > 0)
        {
            var found = left.RemoveAll(x => IsHeld(x.Row, x.Keys) && _held.Add(x.Row.Alias));

            // A reference leads to one row of each.
            found += references.RemoveAll(x =>
                IsHeld(Compared(x.On), besides: x.Target.Alias) && _held.Add(x.Target.Alias!)
            );

            if (found == 0)
            {
                return left[0].Row;
            }
        }

        return null;
    }

    private IReadOnlyList<KeyOfRows> KeysOf(ReadRow row) =>
        row.Entity is { } entity ? KeyOfRows.Of(entity, entities, convention) : [];

    private bool IsHeld(ReadRow row, IReadOnlyList<KeyOfRows> keys) =>
        keys.Any(key =>
            key.Conditions.All(x => IsMet(Of(x, row.Alias), row.Alias))
            && key.Parts.All(x => IsFixed(Of(x, row.Alias), row.Alias, key.HasSameNulls))
        );

    private bool IsMet(SqlExpr condition, string alias) =>
        _facts.Any(x => x.IsOf(alias) && x.Condition.Equals(condition));

    private bool IsFixed(SqlExpr part, string alias, bool takesNull) =>
        _equalities.Any(x =>
            x.IsOf(alias)
            && IsSamePart(x.Part, part)
            && (x.Value is NullExpr ? takesNull : IsValueFor(x.Part, x.Value))
        );

    // The type of a column says nothing of which column it is.
    private static bool IsSamePart(SqlExpr written, SqlExpr part) =>
        (written, part) switch
        {
            (ColumnExpr x, ColumnExpr y) => x.Alias == y.Alias && x.Column == y.Column,
            _ => written.Equals(part),
        };

    private bool IsValueFor(SqlExpr part, SqlExpr value) =>
        IsHeld(value, besides: null) && !ComparesLoosely(part, value);

    // What a function of the database gives may be another value for each row, unless it is declared '@pure'.
    private bool IsHeld(SqlExpr value, string? besides) =>
        !SqlInspect.CallsImpure(value)
        && SqlRewriter.Reads(value).All(x => x == besides || _held.Contains(x));

    // A 'citext' finds equal to it several texts that a key of a 'text' tells apart (044): a column, what a 'let' keeps of
    // one, or the result of a function (062).
    private static bool ComparesLoosely(SqlExpr part, SqlExpr value) =>
        SqlInspect.Any(value, MayEqualAnotherText, skipsSubqueries: false)
        && !MayEqualAnotherText(part);

    private static bool MayEqualAnotherText(SqlExpr expression) =>
        StoredColumn.Of(expression) is { } stored
        && new StoredType(stored.ValueType, stored.ColumnType).MayEqualAnotherText;

    // A part of an optional reference is its column where the reference is there, and a wider whole number is the same
    // number.
    private static SqlExpr Bare(SqlExpr side) =>
        side switch
        {
            GuardedExpr x => Bare(x.Value),
            CastExpr { From.IsInteger: true, To.IsInteger: true } x => Bare(x.Operand),
            _ => side,
        };

    private SqlExpr Of(SqlExpr expression, string alias) => Compared(expression, alias);

    // As it is compared: without parentheses, with the alias of its row, a value that was computed before as what
    // computes it, and a constant as itself.
    private SqlExpr Compared(SqlExpr expression, string? alias = null) =>
        new SqlRewriter(
            column =>
                column.Alias is { } own
                && _computed.TryGetValue((own, column.Column), out var value)
                    ? value
                    : column with
                    {
                        Alias = column.Alias ?? alias ?? _root,
                        Key = default,
                    },
            replaceParam: x =>
                x.Index <= binds.Count
                && binds[x.Index - 1] is { Input: ConstantInput constant } bind
                    ? new WrittenValueExpr(constant, bind.Type)
                    : x
        )
        {
            DropsGroups = true,
            ReplacesColumnsOfNoSource = true,
        }.Rewrite(expression);

    private SeveralRows Said(ReadRow several, ReadRow source, bool takesPage)
    {
        if (several.Entity is not { } entity)
        {
            return new SeveralRows("rows", WithoutKey("what a query gives"));
        }

        var name = entity.Model.Name;
        var rows = $"rows of '{name}'";

        if (entity.Model.IsView)
        {
            return new SeveralRows(rows, WithoutKey("a view"));
        }

        var row = ReferenceEquals(several, source) ? "" : $" in the 'on' of '{several.Alias}'";

        var advice =
            FixedMember(several) is { } member
                ? $"declare '{member}' of '{name}' '@unique' if no two rows have the same"
            : UniqueKeys.Of(entity.Model) is [var key, ..]
                ? $"compare a key of '{name}', as {string.Join(" and ", key.Select(x => $"'{x}'"))}, with '=='{row}"
            : $"declare '@unique' the member of '{name}' that tells its rows apart, and compare it with '=='{row}";

        return new SeveralRows(rows, $"{advice}, {Otherwise(takesPage)}");
    }

    // No write is of these.
    private static string WithoutKey(string rows) =>
        $"{rows} has no key, so {Otherwise(takesPage: true)}";

    private static string Otherwise(bool takesPage) =>
        takesPage ? "write 'order by … take 1', or leave 'one' out" : "or leave 'one' out";

    // The one member of the row that is held to a value, where it is no part of a key already.
    private string? FixedMember(ReadRow row)
    {
        var model = row.Entity!.Model;

        var ofKeys = new HashSet<string>(
            UniqueKeys
                .Of(model)
                .SelectMany(x => x)
                .Concat(
                    model
                        .Indexes.Where(x => x.IsUnique)
                        .SelectMany(x => x.Members.SelectMany(y => y.ReadNames))
                )
        );

        var columns = _equalities
            .Where(x => x.IsOf(row.Alias) && x.Value is not NullExpr && IsValueFor(x.Part, x.Value))
            .Select(x => x.Part)
            .OfType<ColumnExpr>()
            .Where(x => x.Alias == row.Alias)
            .Select(x => x.Column)
            .Distinct()
            .ToList();

        // Of several, which of them tell the rows apart is for the author to say.
        if (columns is not [var column])
        {
            return null;
        }

        var member = model.Properties.FirstOrDefault(x =>
            EntityColumns.ValueColumn(x, convention) == column
        );

        return member is not null && !ofKeys.Contains(member.Name) ? member.Name : null;
    }

    // What every row of the result meets; of a 'left join', only the row that it adds does.
    private sealed record Fact(SqlExpr Condition, string? Row)
    {
        public bool IsOf(string alias) => Row is null || Row == alias;
    }

    private sealed record Equality(SqlExpr Part, SqlExpr Value, string? Row)
    {
        public bool IsOf(string alias) => Row is null || Row == alias;
    }

    private static List<SqlJoin> JoinsToOtherRows(IEnumerable<Stage> stages, List<ReadRow> rows) =>
        [
            .. stages
                .SelectMany(x => x.Steps.Concat(x.FilterJoins).Concat(x.OrderJoins))
                .OfType<SqlJoin>()
                .Where(x => rows.All(row => row.Alias != x.Target.Alias)),
        ];
}
