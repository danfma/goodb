using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Query;

/// <summary>The diagnostic of a unit that reads no collection, and its arguments.</summary>
internal sealed record CollectionRefusal(DiagnosticDescriptor Descriptor, string[] Arguments)
{
    public static CollectionRefusal OfAMutation { get; } =
        new(DiagnosticDescriptors.UnsupportedForm, ["a collection is not read in a mutation"]);
}

/// <summary>
/// The names of a query or a mutation: its alias, parameters and <c>with</c> bindings. It collects the joins that the
/// expressions need and every value they bind, in the order of the SQL parameter numbers.
/// </summary>
internal sealed partial class UnitScope(UnitContext unit, List<DiagnosticInfo> diagnostics)
    : PredicateScope(diagnostics)
{
    private readonly List<SqlBind> _binds = [];

    // The rows of the items read so far, each with how many values were bound when it was first read.
    private readonly List<(ItemRow Item, int Binds)> _items = [];

    // Transactional journal of grouped-stage mutations and sealed post-group lets, rolled back by ReadApart (087).
    private readonly GroupedStageJournal _groupStages = new();

    private readonly GroupKeyPathResolver _groupKeyPaths = new(unit, diagnostics);

    // The number of the parameter of each value. Uses of the same value share it, so that equal expressions are the
    // same SQL: a database takes a key of a distinct result only when it is written as what is selected.
    private readonly Dictionary<(SqlInput Input, GoodbType Type, bool IsList), int> _numbers = [];

    private FilterPresence _filtered = FilterPresence.Nothing;

    private VisibleNames _names = unit.WithoutFrom
        ? VisibleNames.Empty
        : VisibleNames.Of(
            new RowSymbol(unit.Alias, unit.Alias, unit.Root, IsRoot: true)
            {
                Declaration = unit.AliasLocation,
            }
        );

    // Apart from the names: where a named collection is read, fewer rows are visible than have their alias taken.
    private HashSet<string> _takenAliases = unit.WithoutFrom
        ? [SingleRowSource.AliasName]
        : [unit.Alias];

    // Block depth at which each SQL alias was introduced, so hoisted group aggregates refuse enclosing nested aliases (087).
    private ImmutableDictionary<string, int> _aliasDepths = ImmutableDictionary
        .Create<string, int>(System.StringComparer.Ordinal)
        .Add(unit.WithoutFrom ? SingleRowSource.AliasName : unit.Alias, 0);

    // Active grouped stage of the current query block while still open, so outer-row joins cannot enter GROUP BY (087).
    private Stage? _openGroupedStage;

    // How many reads that leave nothing in the statement are around this one (103).
    private int _readsApart;

    // Block depth of the group currently being aggregated by 'from x in g', or null outside a group aggregate (087).
    private int? _groupAggregateDepth;

    public IReadOnlyList<SqlBind> Binds => _binds;

    /// <summary>The rows of the items of maps (047) read so far.</summary>
    public IEnumerable<ItemRow> Items => _items.Select(x => x.Item);

    /// <summary>Remembers the row of an item, for what reads it again to join it once.</summary>
    public ItemRow Keep(ItemRow item)
    {
        _items.Add((item, _binds.Count));

        return item;
    }

    public UnitContext Unit => unit;

    public int Errors =>
        Diagnostics.Count(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

    /// <summary>
    /// Whether what is written there was refused: a collection with a name is read wherever its name is, and is wrong once.
    /// </summary>
    public bool IsInvalid(LocationInfo written) =>
        IsReported(DiagnosticDescriptors.InvalidOperand, written);

    /// <summary>Whether <paramref name="descriptor"/> was reported at that place already.</summary>
    public bool IsReported(DiagnosticDescriptor descriptor, LocationInfo written) =>
        Diagnostics.Any(x => x.Location == written && x.Descriptor == descriptor);

    /// <summary>The <c>when</c> parameters of the clause being translated.</summary>
    public IReadOnlyList<string> Guards { get; private set; } = [];

    // The 'when' parameters around the bound of a page, which is bound for its own 'when' alone.
    private IReadOnlyList<string> GuardsAround { get; set; } = [];

    // The clause being translated that may have a 'when', or null outside of one.
    private OmissibleClause? Clause { get; set; }

    protected override ImmutableHashSet<string> Shown
    {
        get => _names.Shown;
        set => _names = _names with { Shown = value };
    }

    /// <summary>What the <c>where</c> of the command has shown to be there, where the scope is of what comes after it alone (#472).</summary>
    public FilterPresence Filtered
    {
        init => _filtered = value;
    }

    public List<SqlJoin> Joins { get; set; } = [];

    /// <summary>Whether columns of the row are written with its alias.</summary>
    public bool QualifiesRoot { get; set; } = unit.QualifiesRoot;

    /// <summary>Whether there is a row whose members can be read, as the update of an upsert has one.</summary>
    public bool ReadsRow { get; set; } = unit.ReadsRow;

    /// <summary>Whether translation is currently inside a <c>from x in g</c> group aggregate query (087).</summary>
    public bool IsInsideGroupAggregate => _groupAggregateDepth is not null;

    /// <summary>
    /// Where a value of the clause that is read is computed once for the row (103); null where there is no such place.
    /// </summary>
    public ComputedValues? Computed { get; set; }

    /// <summary>The rows of the query block that is read now, once its source is known; null where it has none.</summary>
    public RowLoop? Loop { get; set; }

    /// <summary>The rows of the query blocks around the one that is read now, from the outermost.</summary>
    public ImmutableList<RowLoop> LoopsAround { get; private set; } = [];

    /// <summary>Whether what is read now is computed again for each row of a query (107).</summary>
    public bool IsInLoop => Loop is not null || LoopsAround.Count > 0;

    /// <summary>What computes a value once for each row of the loop that is read, where what is read has a place for it (107).</summary>
    public ComputedValues? ValuesOfTheLoop =>
        IsSkippable || Guards.Count > 0 || IsInsideGroupAggregate ? null : Loop?.Values;

    /// <summary>Whether what is read now is only checked, and the statement has nothing of it.</summary>
    public bool IsReadApart => _readsApart > 0;

    /// <summary>The names of the rows of the <c>from</c> that follows the <c>let</c> that is read, if any (107).</summary>
    public IReadOnlyCollection<string> RowsBelow => _names.RowsBelow;

    /// <summary>What translates the queries in parentheses and the methods of collections; a mutation has none.</summary>
    public CollectionPlanner? Collections { get; set; }

    /// <summary>What translates aggregate functions over collections and inline queries; a mutation has none.</summary>
    public AggregatePlanner? Aggregates { get; set; }

    /// <summary>
    /// What translates the aggregates over a query of the clause of a write that is read (104, 112); null anywhere else.
    /// </summary>
    public WriteQueries? WriteQueries { get; set; }

    /// <summary>The visible names in the current scope.</summary>
    public VisibleNames CurrentNames => _names;

    /// <summary>How many nested query blocks surround the current translation site (087).</summary>
    public int BlockDepth { get; private set; }

    protected override bool ReadsCollections => Collections is not null;

    /// <inheritdoc />
    public override CallSite Site =>
        new(unit.Name, unit.Module, unit.Entities.Functions, unit.Called, unit.JudgedSoFar);

    public override string? JsonReadRefusal => unit.Entities.HasNoSession ? "a migration" : null;

    public override bool HasParameters => !unit.Entities.HasNoSession;

    /// <summary>The number of values bound so far.</summary>
    public int BindCount => _binds.Count;

    /// <summary>The names of the rows that can be read here.</summary>
    public IEnumerable<RowSymbol> Rows => _names.Rows.Values;

    /// <summary>The aliases of the rows around, which a source here must not take.</summary>
    public IEnumerable<string> Aliases => _takenAliases;

    protected override string Subject => unit.Name;

    protected override TargetDatabase Database => unit.Entities.Database;

    /// <summary>Whether parameter <paramref name="parameterIndex"/> (1-based) was bound under one or more <c>when</c> guards.</summary>
    public bool IsGuardedBind(int parameterIndex) =>
        parameterIndex > 0
        && parameterIndex <= _binds.Count
        && _binds[parameterIndex - 1].Guards.Count > 0;

    /// <summary>The nesting depth at which SQL <paramref name="alias"/> was introduced, or 0 when root/unknown (087).</summary>
    public int AliasDepth(string alias) =>
        _aliasDepths.TryGetValue(alias, out var depth) ? depth : 0;

    /// <summary>Records SQL <paramref name="alias"/> at the current <see cref="BlockDepth"/> when first introduced (087).</summary>
    public void DeclareAlias(string alias) => DeclareAlias(alias, BlockDepth);

    /// <summary>Records SQL <paramref name="alias"/> at <paramref name="depth"/> and reserves it as taken (087).</summary>
    public void DeclareAlias(string alias, int depth)
    {
        _takenAliases.Add(alias);

        if (!_aliasDepths.ContainsKey(alias))
        {
            _aliasDepths = _aliasDepths.SetItem(alias, depth);
        }
    }

    /// <summary>
    /// Block depth where a join targeting <paramref name="ownerAlias"/> lives: the current block outside group
    /// aggregates, or at least the active group's block depth inside <c>from x in g</c> (087).
    /// </summary>
    public int JoinTargetDepth(string ownerAlias) =>
        _groupAggregateDepth is { } groupDepth
            ? System.Math.Max(groupDepth, AliasDepth(ownerAlias))
            : BlockDepth;

    /// <summary>
    /// Block depth where <paramref name="join"/>'s target alias lives: the current block outside group aggregates, or
    /// at least the active group's block depth inside <c>from x in g</c> (087).
    /// </summary>
    public int JoinTargetDepth(SqlJoin join) =>
        _groupAggregateDepth is { } groupDepth
            ? System.Math.Max(groupDepth, JoinDepth(join))
            : BlockDepth;

    /// <summary>The maximum block depth of source aliases referenced by <paramref name="join"/>'s condition (087).</summary>
    public int JoinDepth(SqlJoin join)
    {
        var target = join.Target.Alias;
        var maxDepth = 0;

        foreach (var alias in SqlRewriter.Reads(join.On))
        {
            if (alias != target && AliasDepth(alias) is var depth && depth > maxDepth)
            {
                maxDepth = depth;
            }
        }

        return maxDepth;
    }

    /// <summary>
    /// Admits <paramref name="join"/> into <paramref name="targetJoins"/> (or <see cref="Joins"/>) once, refusing any
    /// new join in an open grouped block outside <c>from x in g</c> and recording its target alias depth (087).
    /// </summary>
    public bool TryAddJoin(
        SqlJoin join,
        int aliasDepth,
        LocationInfo location,
        List<SqlJoin>? targetJoins = null
    )
    {
        if (_openGroupedStage is { IsClosed: false } && !IsInsideGroupAggregate)
        {
            Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                location,
                "cannot join or navigate an outer-query row after 'group'; bind the value with 'let' before the subquery or include it in 'by'"
            );

            return false;
        }

        var list = targetJoins ?? Joins;

        if (join.Target.Alias is { } target)
        {
            DeclareAlias(target, aliasDepth);

            if (list.Any(x => x.Target.Alias == target))
            {
                return true;
            }
        }

        list.Add(join);

        return true;
    }

    /// <summary>
    /// Reads what is checked and is not in the statement: an unused <c>let</c>, or an argument that no body reads (103).
    /// What it binds and joins is forgotten, and nothing is computed for it, so there is nothing of that to take back.
    /// </summary>
    public T ReadApart<T>(System.Func<T> read)
    {
        var checkpoint = ScopeCheckpoint.Capture(this);
        var around = Joins;
        Joins = [];
        _readsApart++;

        try
        {
            return read();
        }
        finally
        {
            _readsApart--;
            Joins = around;
            checkpoint.Restore(this);
        }
    }

    /// <inheritdoc cref="ReadApart{T}"/>
    public void ReadApart(System.Action check) =>
        ReadApart(() =>
        {
            check();

            return true;
        });

    private void Restore(int binds, int groupMutations)
    {
        _binds.RemoveRange(binds, _binds.Count - binds);
        _items.RemoveAll(x => x.Binds > binds);

        foreach (var forgotten in _numbers.Where(x => x.Value > binds).ToList())
        {
            _numbers.Remove(forgotten.Key);
        }

        _groupStages.RollbackTo(groupMutations);
    }

    /// <summary>Remembers the active lexical scope within the current query block, for <see cref="Leave"/>.</summary>
    public ScopeFrame Enter() => ScopeFrame.Capture(this);

    /// <summary>
    /// Enters a <c>from x in g</c> group aggregate scope backed by <paramref name="joins"/> at
    /// <paramref name="groupBlockDepth"/>, returning the caller's <see cref="ScopeFrame"/> for <see cref="Leave"/> (087).
    /// </summary>
    public ScopeFrame EnterGroupAggregate(int groupBlockDepth, List<SqlJoin> joins)
    {
        var outer = ScopeFrame.Capture(this);
        Joins = joins;
        _groupAggregateDepth = groupBlockDepth;

        return outer;
    }

    /// <summary>
    /// Atomically enters an isolated nested query block backed by <paramref name="joins"/>, returning the caller's
    /// <see cref="ScopeFrame"/> for <see cref="Leave"/> (087).
    /// </summary>
    public ScopeFrame EnterNestedBlock(List<SqlJoin> joins)
    {
        var outer = ScopeFrame.Capture(this);
        _takenAliases = new(_takenAliases);
        Joins = joins;
        LoopsAround = Loop is null ? LoopsAround : LoopsAround.Add(Loop);
        Loop = null;
        BlockDepth++;
        _openGroupedStage = null;
        _groupAggregateDepth = null;

        return outer;
    }

    public void Leave(ScopeFrame outer) => outer.Restore(this);

    private void RestoreFrame(
        VisibleNames names,
        HashSet<string> takenAliases,
        ImmutableDictionary<string, int> aliasDepths,
        List<SqlJoin> joins,
        int blockDepth,
        Stage? openGroupedStage,
        int? groupAggregateDepth,
        RowLoop? loop,
        ImmutableList<RowLoop> loopsAround
    )
    {
        var leftNestedBlock = BlockDepth != blockDepth;
        _names = names;
        Joins = joins;
        BlockDepth = blockDepth;
        _groupAggregateDepth = groupAggregateDepth;

        if (!leftNestedBlock)
        {
            return;
        }

        Loop = loop;
        LoopsAround = loopsAround;
        _openGroupedStage = openGroupedStage;
        _takenAliases = takenAliases;

        // Preserve aliases recorded at outer block depths while inside the nested block (e.g. hoisted group joins).
        var keptDepths = aliasDepths;

        foreach (var entry in _aliasDepths)
        {
            if (entry.Value <= blockDepth && !keptDepths.ContainsKey(entry.Key))
            {
                keptDepths = keptDepths.SetItem(entry.Key, entry.Value);
                _takenAliases.Add(entry.Key);
            }
        }

        _aliasDepths = keptDepths;
    }

    /// <summary>The names in scope as they are now, which later declarations do not change.</summary>
    public VisibleNames Capture() => _names;

    /// <summary>Makes captured names the visible ones, which <see cref="Leave"/> ends. The aliases taken stay so.</summary>
    public void Use(VisibleNames names) => _names = names;

    public void Declare(RowSymbol row)
    {
        // The entity of a row of a collection is known only here; a parser says that of a row of an entity.
        unit.Names?.Describe(row.Declaration, CombinedRow.NameOf(row.Entity));

        _names = _names.With(row);
        DeclareAlias(row.SqlAlias);
    }

    /// <summary>
    /// Says that the reference of <paramref name="owner"/> leads to <paramref name="row"/>, which a <c>join</c> read
    /// (120). The first that is said stays.
    /// </summary>
    public void Follow(PathRow owner, ReferenceModel reference, RowSymbol row)
    {
        _names = _names.WithFollowed(
            new ReferenceOfRow(owner.Alias, reference.Name, MayBeAbsent: true),
            row
        );

        // A path that always leads to a row does not read one that may be missing.
        if (!row.IsOptional)
        {
            _names = _names.WithFollowed(
                new ReferenceOfRow(owner.Alias, reference.Name, MayBeAbsent: false),
                row
            );
        }
    }

    /// <summary>
    /// The row of a <c>join</c> that a reference of <paramref name="owner"/> leads to, or null where it is joined on its own.
    /// </summary>
    public PathRow? Following(PathRow owner, ReferenceModel reference) =>
        _names.Followed.TryGetValue(
            new ReferenceOfRow(owner.Alias, reference.Name, owner.MayLackRowAfter(reference)),
            out var row
        )
            ? owner.Next(reference, row)
            : null;

    public void Declare(string name, LetSymbol let)
    {
        unit.Names?.Declare(let.Declaration, name, NameKind.Let);

        if (unit.Names is { } names && TypeOf(let) is { } type)
        {
            names.Describe(let.Declaration, type);
        }

        _names = _names.With(name, let);
    }

    // A value that was refused has no type to tell, and what holds rows is read where it is used.
    private static string? TypeOf(LetSymbol let) =>
        let switch
        {
            { Type: { } type } => type,
            { Value: { } value } => value.TypeDescription,
            { Collection: not null } => "a collection",
            _ => null,
        };

    public RowSymbol? Row(string name) => _names.Rows.TryGetValue(name, out var row) ? row : null;

    public LetSymbol? Let(string name) =>
        !_names.Lets.TryGetValue(name, out var let) ? null
        : _readsApart > 0 && let.Checked is { } value ? let with { Value = value.Now }
        : _groupStages.Resolve(let);

    /// <summary>
    /// A name for the row of a query that a message shows: nothing in sight has it, and nothing had it before a group,
    /// whose rows could not take it (#432).
    /// </summary>
    public string NameOfNewRow() =>
        FreeName.Like(
            "x",
            x =>
                Row(x) is not null
                || Let(x) is not null
                || Group(x) is not null
                || GroupShape(x) is not null
                || WasBeforeGroup(x)
                || unit.Parameters.Any(y => y.Name == x)
                || unit.Bindings.ContainsKey(x)
                || DeclaresFunction(x)
        );

    /// <summary>Whether an expression reads a member of a row or group, itself or through a <c>let</c>.</summary>
    public bool ReadsAnyRow(Expression expression) =>
        expression
            .DescendantsAndSelf()
            .Any(x =>
                x switch
                {
                    NameExpression name => NamesRow(name),
                    AggregateCallExpression call => ReadsAnyRow(call.Argument),
                    SubqueryExpression subquery => subquery.Query.IsGroupSource
                        || (
                            subquery.Query.SourceSegments.Count > 1
                            && NamesRow(
                                new NameExpression(subquery.Query.SourceSegments, subquery.Location)
                            )
                        ),
                    // The collection of 'x in name' is not a node of its own, and a 'let' can name one of a row.
                    MembershipExpression { Parameter: { } list } => LetReadsRow(list.Name),
                    _ => false,
                }
            );

    private bool NamesRow(NameExpression name)
    {
        var first = name.Segments[0].Text;

        if (_names.Rows.TryGetValue(first, out var row))
        {
            return name.Segments.Count > 1 || row.IsOptional;
        }

        if (_names.GroupShapes.ContainsKey(first))
        {
            return name.Segments.Count > 1;
        }

        if (_names.Groups.ContainsKey(first))
        {
            return true;
        }

        return LetReadsRow(first);
    }

    private bool LetReadsRow(string name) =>
        _names.Lets.TryGetValue(name, out var let) && let.ReadsRow;

    public override bool IsKey(Expression expression) =>
        expression switch
        {
            ParameterExpression x => unit.Parameters.Any(p =>
                p.Name == x.Name && p.EntityTypeLocation is not null
            ),
            NameExpression { Segments.Count: 1 } x => IsKeyName(x.Segments[0].Text),
            NameExpression x => Row(x.Segments[0].Text) is { } row
                ? ColumnsAlong(row, x.Segments) is { IsReference: true }
            : Group(x.Segments[0].Text) is { } group
            && x.Segments.Count >= 2
            && group.Keys.TryGetValue(x.Segments[1].Text, out var groupKey)
                ? IsGroupKeyPath(groupKey, x.Segments)
            : GroupShape(x.Segments[0].Text) is { } shapeRow
            && x.Segments.Count == 2
            && shapeRow.Fields.TryGetValue(x.Segments[1].Text, out var shapeField)
                ? shapeField.Value.Key is not null
            : IsKeyOfRecord(x),
            _ => false,
        };

    private bool IsKeyOfRecord(NameExpression name) =>
        name.Segments.Count == 2
        && RecordNamed(name.Segments[0].Text) is { } source
        && source.Record.References.Any(x => x.Name == name.Segments[1].Text);

    private bool IsKeyName(string name) =>
        Let(name) is { } let
            ? let.Value?.Key is not null
            : unit.Bindings.TryGetValue(name, out var binding) && binding?.Entity is not null;

    public override Operand? Session(SessionExpression value)
    {
        if (unit.Entities.SessionValue(value.Value.Of(unit.Module)) is not { } access)
        {
            ReportUnknownSession(value.Value.SeenFrom(unit.Module), value.Location);

            return null;
        }

        if (unit.Entities.HasNoSession)
        {
            Report(
                DiagnosticDescriptors.SessionValueNotAllowed,
                value.Location,
                $"a migration has no session, so it has no value of '{value.Written}'"
            );

            return null;
        }

        return Bind(access.Input, GoodbType.From(access.Declared.DslType)) with
        {
            Scalar = access.Declared.Scalar,
        };
    }

    // The name that the unit wrote is told of by its module, and where the value is declared.
    private void ReportUnknownSession(SessionName name, LocationInfo location) =>
        Report(
            SeenSessions.Unknown(
                name,
                unit.Module,
                location,
                unit.Entities.ModulesWithSession(name.Name)
            )
        );

    /// <summary>
    /// The session value that a member takes by default, with the module that declares it, held to the
    /// <paramref name="limit"/> of its column (079). Null without a declaration of the value, which is said of the schema,
    /// and the unit is then left out.
    /// </summary>
    public ParamValue? SessionDefault(SessionName name, DecimalLimit? limit)
    {
        if (unit.Entities.SessionValue(name) is not { } access)
        {
            unit.Called.AddRefused();

            return null;
        }

        var type = GoodbType.From(access.Declared.DslType);

        return new ParamValue(Add(access.Input with { Limit = limit }, type), type);
    }

    public override Operand? Name(NameExpression name)
    {
        var first = name.Segments[0];

        if (Row(first.Text) is null && RecordNamed(first.Text) is { } record)
        {
            return MemberOfRecord(record, name);
        }

        if (name.Segments.Count == 1)
        {
            return Bare(first);
        }

        if (EachIn(name) is { } each)
        {
            ReportEachOutsideAggregate(name, each);

            return null;
        }

        if (Group(first.Text) is { } group)
        {
            return ReadGroupKey(group, name);
        }

        if (GroupShape(first.Text) is { } shapeRow)
        {
            return ReadGroupShapeMember(shapeRow, name);
        }

        if (Row(first.Text) is not { } row)
        {
            ReportNoRow(first, name.Segments[1]);

            return null;
        }

        Say(first, row);

        if (!CheckConditionalAccess(name.Segments, row))
        {
            return null;
        }

        if (ComputedAt(row, name.Segments) is { } computed)
        {
            return ReadComputed(computed, name);
        }

        if (ColumnsAlong(row, name.Segments) is { } held)
        {
            SayMembers(name.Segments, held.Declarations);

            return AsShownByFilter(name, row, held.Hops.Count, Read(held, row, name.Location));
        }

        var path = NavigationPath.Resolve(
            row.Entity,
            [.. name.Segments.Skip(1).Select(x => x.Text)],
            unit.Entities,
            unit.Convention,
            out var failure
        );

        if (path is null)
        {
            ReportPath(name, failure!, unit.Name);
            return null;
        }

        SayMembers(name.Segments, path);

        if (AddNavigationJoins(path.Hops, row, name.Location) is not { } alias)
        {
            return null;
        }

        var read = new Operand(
            unit.Entities.ColumnOf(
                path.Owner,
                path.Member,
                QualifiesRoot || !row.IsRoot || path.Hops.Count > 0 ? alias : null,
                unit.Convention
            ),
            GoodbType.From(path.Member.DslType),
            path.Member
        )
        {
            Absence = Absence.If(path.Member.IsNullable || path.MayBeAbsent || row.IsOptional),
        };

        return AsShownByFilter(name, row, path.Hops.Count, read);
    }

    // A member of the row, or a part of the key that one of its references holds, where the 'where' has shown it.
    private Operand? AsShownByFilter(NameExpression name, RowSymbol row, int hops, Operand? read)
    {
        if (
            read is not { CanBeNull: true }
            || hops > 0
            || !row.IsRoot
            || name.IsOfBody
            || !_filtered.Members.Contains(name.Segments[1].Text)
        )
        {
            return read;
        }

        return read with
        {
            Absence = Absence.ShownByFilter,
            Key = read.Key is { } key
                ? key with
                {
                    Parts = [.. key.Parts.Select(x => x with { Absence = Absence.ShownByFilter })],
                }
                : null,
        };
    }

    /// <summary>
    /// Where <c>each</c> follows a collection or a group in <paramref name="path"/> (087), or null: it is any other name
    /// everywhere else.
    /// </summary>
    public int? EachIn(NameExpression path)
    {
        for (var i = 1; i < path.Segments.Count; i++)
        {
            if (path.Segments[i].Text == EachForm.Word && HoldsItems(path.UpTo(i)))
            {
                return i;
            }
        }

        return null;
    }

    private bool HoldsItems(NameExpression path) =>
        path.Segments.Count == 1 && Group(path.Segments[0].Text) is not null
        || IsCollection(path)
        || IsValueCollection(path);

    private void ReportEachOutsideAggregate(NameExpression path, int each)
    {
        var member = each == path.Segments.Count - 1 ? "member" : path.Segments[each + 1].Text;

        Report(
            DiagnosticDescriptors.EachOutsideAggregate,
            path.Segments[each].Location,
            $"'each' stands only in the argument of 'sum', 'average', 'min' or 'max', as in 'sum({path.UpTo(each + 1).Path}.{member})'"
        );
    }

    /// <summary>Says that <paramref name="segment"/> is the name of that row.</summary>
    public void Say(NameSegment segment, RowSymbol row)
    {
        // The row of an item, or of a value that an entity holds, has no name that is written, and 'this' is a word.
        if (segment.Text[0] == ReadValuesQuery.Hidden || segment.Text == WrittenFunction.This)
        {
            return;
        }

        unit.Names?.Add(segment.Location, segment.Text, NameKind.RowAlias, row.Declaration);
    }

    // The references followed and the member read, after the segment of the row.
    private void SayMembers(EquatableArray<NameSegment> segments, NavigationPath path)
    {
        if (unit.Names is not null)
        {
            SayMembers(
                segments,
                [.. path.Hops.Select(x => x.Reference.DeclaredAt), path.Member.DeclaredAt]
            );
        }
    }

    private void SayMembers(
        EquatableArray<NameSegment> segments,
        IReadOnlyList<LocationInfo?> declarations
    )
    {
        for (var i = 0; i < declarations.Count; i++)
        {
            var member = segments[i + 1];

            // The member that a collection of values reads is written by nobody, and stands where its row does. The row
            // of an item has no name either, and what is read of it does.
            if (
                segments[0].Text[0] == ReadValuesQuery.Hidden
                && member.Location == segments[0].Location
            )
            {
                continue;
            }

            // What no file declares, as the position of an item (048), is named as what a value has of its own.
            unit.Names?.Add(
                member.Location,
                member.Text,
                declarations[i] is null ? NameKind.BuiltinMember : NameKind.Member,
                declarations[i]
            );
        }
    }

    // The computed member (106) that a name ends at, of its row or of one that it refers to; null for any other name.
    private ComputedRead? ComputedAt(RowSymbol row, EquatableArray<NameSegment> segments)
    {
        var members = unit.Entities.Functions.Written.RowMembers;
        var last = segments[segments.Count - 1].Text;

        if (segments.Count < 2 || !members.HasOneNamed(last))
        {
            return null;
        }

        var owner = row.Entity;
        var canBeMissing = row.IsOptional;
        var declarations = new List<LocationInfo?>();

        foreach (var segment in segments.Skip(1).Take(segments.Count - 2))
        {
            var reference = owner.Model.References.FirstOrDefault(x =>
                x.Kind == ReferenceKind.Ref && x.Name == segment.Text
            );

            if (reference is null || unit.Entities.Target(owner, reference) is not { } target)
            {
                return null;
            }

            declarations.Add(reference.DeclaredAt);
            canBeMissing |= !reference.IsRequired;
            owner = target;
        }

        return members.Find(owner, last) is { } member
            ? new ComputedRead(member, canBeMissing, declarations)
            : null;
    }

    private Operand? ReadComputed(ComputedRead computed, NameExpression name)
    {
        SayMembers(name.Segments, computed.Declarations);

        var last = name.Segments[name.Segments.Count - 1];
        var path = name.UpTo(name.Segments.Count - 1);

        return Calls(new PredicateTranslator(this))
            .MemberOfRow(
                computed.Member,
                new BodyRow(
                    path.Segments,
                    IsConditional: last.IsConditional && path.Segments.Count == 1,
                    last.Location
                ),
                computed.CanBeMissing,
                name
            );
    }

    /// <inheritdoc />
    public override Operand? PresenceOfRow(NameExpression row)
    {
        if (ReachedBy(row) is not { } reached)
        {
            return null;
        }

        if (PresenceColumn(reached.Entity) is not var (column, stored))
        {
            Report(
                DiagnosticDescriptors.InvalidCollectionUse,
                row.Location,
                $"'{row.Path}' has no required member that says whether the row is there, which a computed member asks here"
            );

            return null;
        }

        return ColumnOf(reached, column, stored, row.Location) is { } read
            ? new Operand(read, stored.Value) { Absence = Absence.Possible }
            : null;
    }

    /// <inheritdoc />
    public override SqlExpr? KeptColumnOf(NameExpression row, string member) =>
        ReachedBy(row) is { } reached && reached.Entity.Model.KeptMember(member) is { } kept
            ? ColumnOf(
                reached,
                EntityColumns.ValueColumn(kept, unit.Convention),
                kept.Stored,
                row.Location
            )
            : null;

    // The row that a path ends at, whose every step but the first is a reference.
    private ReachedRow? ReachedBy(NameExpression row)
    {
        if (Row(row.Segments[0].Text) is not { } first)
        {
            return null;
        }

        var owner = first.Entity;
        var hops = new List<NavigationHop>();

        foreach (var segment in row.Segments.Skip(1))
        {
            var reference = owner.Model.References.First(x => x.Name == segment.Text);
            var target = unit.Entities.Target(owner, reference)!;

            hops.Add(
                new NavigationHop(
                    reference,
                    target.Model,
                    target.DefaultSchema,
                    unit.Entities.ColumnsOf(owner, reference, unit.Convention)
                )
            );

            owner = target;
        }

        return new ReachedRow(first, hops, owner);
    }

    // The column of that row, which is joined for it; null after saying that it cannot be.
    private ColumnExpr? ColumnOf(
        ReachedRow reached,
        string column,
        StoredType stored,
        LocationInfo location
    )
    {
        if (AddNavigationJoins(reached.Hops, reached.First, location) is not { } alias)
        {
            return null;
        }

        var qualifier =
            QualifiesRoot || !reached.First.IsRoot || reached.Hops.Count > 0 ? alias : null;

        return new ColumnExpr(qualifier, column, stored);
    }

    // What a name reads from the columns of a reference, which the row that refers holds itself: a reference key
    // (single-part, composite, or alternate `by (…)`), a nested reference part of a key, or one value member of the
    // key (no join). Null for any other name, which is read from the joined row (040, 086).
    private HeldColumns? ColumnsAlong(RowSymbol row, EquatableArray<NameSegment> segments)
    {
        var owner = row.Entity;
        var hops = new List<NavigationHop>();

        for (var i = 1; i < segments.Count; i++)
        {
            var reference = owner.Model.References.FirstOrDefault(x =>
                x.Kind == ReferenceKind.Ref && x.Name == segments[i].Text
            );

            if (reference is null || unit.Entities.Target(owner, reference) is not { } target)
            {
                return null;
            }

            var columns = unit.Entities.ColumnsOf(owner, reference, unit.Convention);
            var rest = segments.Skip(i + 1).Select(x => x.Text).ToList();

            var under = columns
                .Where(x =>
                    x.Path.Count >= rest.Count && x.Path.Take(rest.Count).SequenceEqual(rest)
                )
                .ToList();

            if (under.Count > 0 && HoldsWhole(target, rest, under))
            {
                return Held(hops, owner, reference, target, rest, under);
            }

            hops.Add(new NavigationHop(reference, target.Model, target.DefaultSchema, columns));
            owner = target;
        }

        return null;
    }

    // What the columns under the path are: a value of the key, or the key of an entity.
    private HeldColumns? Held(
        IReadOnlyList<NavigationHop> hops,
        CatalogEntity owner,
        ReferenceModel reference,
        CatalogEntity target,
        List<string> path,
        List<ReferenceColumn> columns
    )
    {
        if (
            KeyPathMetadata.PartAt(unit.Entities, owner, reference, target, path, declarations: [])
            is not { } part
        )
        {
            return null;
        }

        var keyType = part.Member is null
            ? KeyPathMetadata.ResolveKeyType(unit.Entities, unit.Convention, part)
            : null;

        if (part.Member is null && keyType is null)
        {
            return null;
        }

        return new HeldColumns(
            hops,
            reference,
            part.Entity,
            columns,
            part.Member,
            [
                .. hops.Select(x => x.Reference.DeclaredAt),
                reference.DeclaredAt,
                .. part.Declarations,
            ],
            owner,
            path
        )
        {
            KeyType = keyType,
        };
    }

    // Whether the columns under a path are all that it stands for: a part of a key that is a reference shares some of
    // its columns with the members of that key, and is read through a join then. A value of that part is one column.
    private bool HoldsWhole(CatalogEntity target, List<string> path, List<ReferenceColumn> under)
    {
        var entity = target;

        foreach (var name in path)
        {
            var reference = entity.Model.References.FirstOrDefault(x => x.Name == name);

            if (reference is null)
            {
                return true;
            }

            if (reference.HasSharedParts)
            {
                return under.Any(x => x.Path.Count == path.Count)
                    || under.Count
                        == unit.Entities.ColumnsOf(entity, reference, unit.Convention).Count;
            }

            if (unit.Entities.Target(entity, reference) is not { } next)
            {
                return true;
            }

            entity = next;
        }

        return true;
    }

    /// <summary>The entity whose key a parameter of the unit holds, or null.</summary>
    public CatalogEntity? KeyEntityOf(string parameter) =>
        unit.Parameters.FirstOrDefault(x => x.Name == parameter) is { } declared
        && declared.KeyModule is { } module
            ? unit.Entities.Find(declared.DslType, module)
            : null;

    private Operand? Read(HeldColumns held, RowSymbol row, LocationInfo location)
    {
        var alias =
            held.Hops.Count == 0 ? row.SqlAlias : AddNavigationJoins(held.Hops, row, location);

        if (alias is null)
        {
            return null;
        }

        var qualifier = QualifiesRoot || !row.IsRoot || held.Hops.Count > 0 ? alias : null;

        var mayBeAbsent =
            row.IsOptional
            || !held.Reference.IsRequired
            || held.Hops.Any(x => !x.Reference.IsRequired);

        // A shared column (or a non-nullable shared column on an all-shared optional reference) holds a value even
        // when the reference is absent, which the guard columns say. An own column needs no guard: a CHECK makes the
        // own columns of a reference null together, and a guard around one keeps an index over them from being used.
        var guards = !held.Reference.IsRequired
            ? GuardColumnsOf(held, qualifier)
            : new EquatableArray<ColumnExpr>([]);

        var guardExprs = new EquatableArray<SqlExpr>([.. guards]);

        var guardNames = new HashSet<string>(
            guards.Select(x => x.Column),
            System.StringComparer.Ordinal
        );

        Operand ColumnOperand(ReferenceColumn x)
        {
            var column = (SqlExpr)
                unit.Entities.ColumnOf(held.Owner, x.Column, x.Stored, qualifier, unit.Convention);

            var needsGuard =
                guards.Count > 0
                && x.IsShared
                && (guardNames.Count > 1 || !guardNames.Contains(x.Column));

            return new Operand(
                needsGuard ? new GuardedExpr(guardExprs, column) : column,
                x.Stored.Value,
                held.Member
            )
            {
                Absence = Absence.If(mayBeAbsent),
            };
        }

        return held.IsReference
            ? KeyOperand(held, guards, Absence.If(mayBeAbsent), ColumnOperand)
            : ColumnOperand(held.Columns[0]);
    }

    // The key that the columns of a reference make; null where they do not hold all of it.
    private Operand? KeyOperand(
        HeldColumns held,
        EquatableArray<ColumnExpr> guards,
        Absence absence,
        System.Func<ReferenceColumn, Operand> read
    )
    {
        var keyType = held.KeyType!;

        var byReferred = held
            .Columns.GroupBy(x => ReferredColumn(held, x), System.StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), System.StringComparer.Ordinal);

        var heldNames = keyType.Parts.Select(x => x.Column).ToList();

        if (heldNames.Count == 0 || !heldNames.All(byReferred.ContainsKey))
        {
            return null;
        }

        var keyParts = heldNames.Select(x => read(byReferred[x])).ToList();

        return new Operand(keyParts[0].Sql, GoodbType.From(held.Entity.Model.Name))
        {
            Absence = absence,
            Key = new CompositeValue(held.Entity, keyType, keyParts, heldNames)
            {
                PresenceGuards = [.. guards],
                SuggestedPart = held
                    .Columns.FirstOrDefault(x => !x.IsShared && x.Part is not null)
                    ?.Part,
                ExtraParts =
                [
                    .. byReferred
                        .Where(x => !heldNames.Contains(x.Key))
                        .Select(x => new CarriedKeyColumn(x.Key, read(x.Value))),
                ],
                PartPaths =
                [
                    .. heldNames.Select(x =>
                        (IReadOnlyList<string>)[.. byReferred[x].Path.Skip(held.Path.Count)]
                    ),
                ],
            },
        };
    }

    // The column, in the table of the entity that is compared, that one of these holds: what two keys pair their parts by,
    // however each of them is reached.
    private string ReferredColumn(HeldColumns held, ReferenceColumn column) =>
        KeyPathMetadata.ReferredColumn(
            unit.Entities,
            unit.Convention,
            unit.Entities.Target(held.Owner, held.Reference)!,
            column.Referenced,
            held.Path
        );

    /// <summary>
    /// Joins what <paramref name="hops"/> lead to from <paramref name="row"/>, each once, and returns the alias of the
    /// last; null after reporting why it cannot.
    /// </summary>
    public string? AddNavigationJoins(
        IReadOnlyList<NavigationHop> hops,
        RowSymbol row,
        LocationInfo location
    )
    {
        var path = JoinPath.Build(hops, row, this, unit.Convention);
        var depth = JoinTargetDepth(path.From);

        foreach (var join in path.Joins)
        {
            if (!TryAddJoin(join, depth, location))
            {
                return null;
            }
        }

        return path.End.Alias;
    }

    private EquatableArray<ColumnExpr> GuardColumnsOf(HeldColumns held, string? qualifier) =>
        new([
            .. unit
                .Entities.ColumnsOf(held.Owner, held.Reference, unit.Convention)
                .GuardColumns()
                .Select(x => new ColumnExpr(qualifier, x.Column, x.Stored)),
        ]);

    // The parts of a key that a parameter or a binding holds, each bound by itself. None for a key without a column,
    // which names no member of the entity: the schema has that error.
    private Operand? Held(
        CatalogEntity entity,
        EntityKeyType? keyType,
        System.Func<ReferenceKeyPart, SqlInput> input
    )
    {
        if (keyType is null || keyType.Parts.Count == 0)
        {
            return null;
        }

        var parts = keyType.Parts.Select(x => PartOf(x, input)).ToList();

        return new Operand(parts[0].Sql, GoodbType.From(entity.Model.Name))
        {
            Key = new CompositeValue(
                entity,
                keyType,
                parts,
                [.. keyType.Parts.Select(x => x.Column)]
            ),
        };
    }

    private Operand PartOf(KeyProperty part, System.Func<ReferenceKeyPart, SqlInput> input) =>
        Bind(
            input(new ReferenceKeyPart(part.Name) { CSharp = part.CSharp }),
            GoodbType.From(part.DslType)
        );

    private void ReportNoRow(NameSegment first, NameSegment member)
    {
        if (_names.Lets.ContainsKey(first.Text))
        {
            Invalid(first.Location, $"'{first.Text}' is a value, which has no members");

            return;
        }

        if (ReportIfPreGroup(first, member))
        {
            return;
        }

        ReportUndeclared(first);
    }

    /// <summary>Reports a name that is of no row here, which may be one of the <c>from</c> below (107).</summary>
    public void ReportUndeclared(NameSegment name) =>
        Report(
            DiagnosticDescriptors.UndeclaredAlias,
            name.Location,
            name.Text,
            RowsBelow.Contains(name.Text)
                ? $"; '{name.Text}' is a row of the 'from' below, and a 'let' that reads it is written after that 'from'"
                : string.Empty
        );

    // '?.' is written exactly where the row itself may be missing: after the alias of a left join.
    public bool CheckConditionalAccess(EquatableArray<NameSegment> segments, RowSymbol row)
    {
        for (var i = 1; i < segments.Count; i++)
        {
            var segment = segments[i];
            var isExpected = i == 1 && row.IsOptional;

            if (segment.IsConditional == isExpected)
            {
                continue;
            }

            Report(
                isExpected
                    ? DiagnosticDescriptors.MissingConditionalAccess
                    : DiagnosticDescriptors.NeedlessConditionalAccess,
                segment.Location,
                segments[i - 1].Text,
                segment.Text
            );

            return false;
        }

        return true;
    }

    // The entity of the table is how the engine reads it: a unit does not read an item of it by key (048).
    private Operand? RefuseItemOfATable(ItemExpression item)
    {
        Report(
            DiagnosticDescriptors.InvalidItemRead,
            item.Location,
            "a map with a table of its own is not read by key; shape the whole map, or search it"
        );

        return null;
    }

    public override Operand? ItemPresence(ItemExpression item) =>
        Collections is null ? RefuseCollection(item)
        : IsOfATable(item) ? RefuseItemOfATable(item)
        : Collections.Item(
            item,
            row =>
                RowPresence(
                    new NameExpression(
                        new EquatableArray<NameSegment>([new NameSegment(row.Name, item.Location)]),
                        item.Location
                    )
                )
        );

    public override Operand? RowPresence(NameExpression name)
    {
        if (name.Segments.Count != 1 || Row(name.Segments[0].Text) is not { IsOptional: true } row)
        {
            return null;
        }

        Say(name.Segments[0], row);

        if (PresenceColumn(row.Entity) is not var (column, stored))
        {
            Report(
                DiagnosticDescriptors.InvalidCollectionUse,
                name.Location,
                $"'{name.Segments[0].Text}' has no required member that says whether the row is there"
            );

            return null;
        }

        return new Operand(new ColumnExpr(row.SqlAlias, column, stored), stored.Value)
        {
            Absence = Absence.Possible,
        };
    }

    // A column that every row of the entity has a value in: its key, else a required member, of which a document, a
    // collection or bytes come last, since the whole value is read only to know that it is there.
    public (string Column, StoredType Stored)? PresenceColumn(CatalogEntity entity)
    {
        var required = entity.Model.Properties.Where(x => !x.IsNullable).ToList();

        var small =
            EntityColumns.SingleKey(entity.Model)
            ?? required.FirstOrDefault(x => GoodbType.From(x.DslType).IsSmall);

        return small is not null
            ? ColumnOf(small)
            : RequiredReference(entity) ?? (required.Count > 0 ? ColumnOf(required[0]) : null);
    }

    private (string Column, StoredType Stored)? ColumnOf(PropertyModel property) =>
        (EntityColumns.ValueColumn(property, unit.Convention), property.Stored);

    private (string Column, StoredType Stored)? RequiredReference(CatalogEntity entity)
    {
        foreach (var reference in entity.Model.References)
        {
            if (
                reference is { IsRequired: true, IsRefused: false, Kind: ReferenceKind.Ref }
                && unit.Entities.Target(entity, reference) is { } target
                && (reference.HasExplicitKey || EntityColumns.HasIdentity(target.Model))
            )
            {
                var own = unit.Entities.ColumnsOf(entity, reference, unit.Convention).Own();

                if (own.Count > 0)
                {
                    return (own[0].Column, own[0].Stored);
                }
            }
        }

        return null;
    }

    public override bool IsCollection(Expression receiver) =>
        receiver.Unwrapped switch
        {
            SubqueryExpression => true,
            NameExpression x => IsCollectionName(x),
            _ => false,
        };

    private bool IsCollectionName(NameExpression name)
    {
        var first = name.Segments[0].Text;

        if (name.Segments.Count == 1)
        {
            return Let(first)?.Collection is not null;
        }

        if (Row(first) is not { } row)
        {
            return false;
        }

        var owner = row.Entity;

        for (var i = 1; i < name.Segments.Count; i++)
        {
            var reference = owner.Model.References.FirstOrDefault(x =>
                x.Name == name.Segments[i].Text
            );

            if (reference is null)
            {
                return false;
            }

            if (i == name.Segments.Count - 1)
            {
                return reference.Kind != ReferenceKind.Ref;
            }

            if (
                reference.Kind != ReferenceKind.Ref
                || unit.Entities.Target(owner, reference) is not { } target
            )
            {
                return false;
            }

            owner = target;
        }

        return false;
    }

    public override bool IsValueCollection(Expression receiver)
    {
        if (receiver.Unwrapped is not NameExpression name)
        {
            return false;
        }

        var first = name.Segments[0].Text;

        if (name.Segments.Count == 1)
        {
            return Let(first)?.Value?.Type.IsCollection == true;
        }

        if (Row(first) is not { } row)
        {
            return false;
        }

        var owner = row.Entity;

        // Every name but the last is a reference to one entity.
        for (var i = 1; i < name.Segments.Count - 1; i++)
        {
            var reference = owner.Model.References.FirstOrDefault(x =>
                x.Kind == ReferenceKind.Ref && x.Name == name.Segments[i].Text
            );

            if (reference is null || unit.Entities.Target(owner, reference) is not { } target)
            {
                return false;
            }

            owner = target;
        }

        var member = name.Segments[name.Segments.Count - 1].Text;

        return owner.Model.PlaceOf(member) == CollectionStorage.Column;
    }

    public override GoodbType? JsonTypeOf(Expression receiver)
    {
        var type = receiver.Unwrapped switch
        {
            ParameterExpression parameter => ParameterJsonType(parameter.Name),
            NameExpression name => NameJsonType(name),
            FunctionExpression { IsOfTheDatabase: true } call => FunctionJsonType(call),
            CoalesceExpression coalesce => JsonTypeOf(coalesce.Left) ?? JsonTypeOf(coalesce.Right),
            ChoiceExpression choice => JsonTypeOf(choice.Then) ?? JsonTypeOf(choice.Otherwise),
            _ => null,
        };

        return type is { IsJson: true } ? type : null;
    }

    private GoodbType? ParameterJsonType(string name) =>
        unit.Parameters.FirstOrDefault(x => x.Name == name && !x.IsList) is { } parameter
            ? GoodbType.From(parameter.DslType)
            : null;

    private GoodbType? FunctionJsonType(FunctionExpression call) =>
        unit.Entities.Functions.ResultTypeOf(call, unit.Module);

    private GoodbType? NameJsonType(NameExpression name)
    {
        var first = name.Segments[0].Text;

        if (name.Segments.Count == 1)
        {
            if (Let(first)?.Value is { } letValue)
            {
                return letValue.Type;
            }

            if (unit.Bindings.TryGetValue(first, out var binding) && binding is { Entity: null })
            {
                return binding.Type;
            }

            return ParameterJsonType(first);
        }

        if (
            name.Segments.Count == 2
            && GroupShape(first) is { } shapeRow
            && shapeRow.Fields.TryGetValue(name.Segments[1].Text, out var shapeField)
        )
        {
            return shapeField.Value.Type;
        }

        if (
            name.Segments.Count == 2
            && Row(first) is null
            && RecordNamed(first) is { } recordSource
        )
        {
            var member = recordSource.Record.Members.FirstOrDefault(x =>
                x.Name == name.Segments[1].Text
            );

            return member is null ? null : GoodbType.From(member.DslType);
        }

        if (Row(first) is not { } row)
        {
            return null;
        }

        var owner = row.Entity;

        for (var i = 1; i < name.Segments.Count - 1; i++)
        {
            var reference = owner.Model.References.FirstOrDefault(x =>
                x.Kind == ReferenceKind.Ref && x.Name == name.Segments[i].Text
            );

            if (reference is null || unit.Entities.Target(owner, reference) is not { } target)
            {
                return null;
            }

            owner = target;
        }

        var propertyName = name.Segments[name.Segments.Count - 1].Text;
        var property = owner.Model.Properties.FirstOrDefault(x => x.Name == propertyName);

        return property is not null ? GoodbType.From(property.DslType)
            : unit.Entities.Functions.Written.RowMembers.Find(owner, propertyName) is { } computed
                ? Site.Judged(computed).ResultType
            : null;
    }

    public override ReferenceModel? TableCollectionOf(Expression receiver) =>
        ReferenceOf(receiver) is { Place: CollectionStorage.Table } collection ? collection : null;

    public override Operand? Holds(
        CallExpression call,
        string member,
        ValueCollectionSearch search
    ) => Collections is null ? RefuseCollection(call) : Collections.Holds(call, member, search);

    public override SqlExpr? MapKey(Expression key, GoodbType type)
    {
        if (
            key.Unwrapped is ParameterExpression parameter
            && MayBeMissing(parameter)
            && !IsShownAnywhere(parameter.Name)
        )
        {
            ReportMissing(parameter.Name, key.Location);

            return null;
        }

        if (KeyInput(key, type) is not { } input)
        {
            Invalid(key.Location, $"a {type.Name} key is sought by a parameter or a literal of it");

            return null;
        }

        var text = GoodbType.String;

        return new ParamExpr(Add(new MapKeyInput(input, type), text), text);
    }

    private SqlInput? KeyInput(Expression key, GoodbType type) =>
        key.Unwrapped switch
        {
            ParameterExpression x
                when unit.Parameters.FirstOrDefault(p => p.Name == x.Name)
                    is { IsList: false } declared
                    && declared.DslType == type.Name => KeyInputOf(declared, type),
            LiteralExpression x when WrittenKey.IsOf(x, type) => ConstantInput.Written(
                x.Text,
                type
            ),
            _ => null,
        };

    private ParameterInput KeyInputOf(QueryParameter declared, GoodbType type) =>
        InputOf(declared, type) with
        {
            IsAskedForInSql = IsAskedForInSql(declared),
        };

    // A map whose elements are entities of their own, and no column or member of them that holds values.
    public override bool IsEntityItem(ItemExpression item) =>
        !IsValueCollection(item.Receiver)
        && IsCollection(item.Receiver)
        && ReferenceOf(item.Receiver)?.Storage is null;

    /// <summary>What the collection that an expression names is declared as, or null where it names none.</summary>
    public ReferenceModel? ReferenceOf(Expression collection)
    {
        var written = collection.Unwrapped;

        if (written is not NameExpression name)
        {
            return null;
        }

        if (name.Segments.Count == 1)
        {
            return Let(name.Segments[0].Text) is { Collection: { } named, Among: { } among }
                ? ReferenceAmong(named, among)
                : null;
        }

        if (Row(name.Segments[0].Text) is not { } row)
        {
            return null;
        }

        var owner = row.Entity;

        for (var i = 1; i < name.Segments.Count; i++)
        {
            var reference = owner.Model.References.FirstOrDefault(x =>
                x.Name == name.Segments[i].Text
            );

            if (reference is null || unit.Entities.Target(owner, reference) is not { } target)
            {
                return null;
            }

            if (i == name.Segments.Count - 1)
            {
                return reference;
            }

            owner = target;
        }

        return null;
    }

    /// <summary>
    /// The entity of the items of a collection or of a group, or null where it is not known, as for a <c>let</c> that
    /// names a query.
    /// </summary>
    public CatalogEntity? ItemsOf(NameExpression source)
    {
        var first = source.Segments[0].Text;

        if (source.Segments.Count == 1)
        {
            if (Group(first)?.Payload is GroupRowPayload.OfRow grouped)
            {
                return grouped.Row.Entity;
            }

            if (Let(first) is not { Collection: NameExpression named, Among: { } among })
            {
                return null;
            }

            var outer = Enter();
            Use(among);
            var items = ItemsOf(named);
            Leave(outer);

            return items;
        }

        var owner = Row(first)?.Entity;

        for (var i = 1; i < source.Segments.Count && owner is not null; i++)
        {
            var reference = owner.Model.References.FirstOrDefault(x =>
                x.Name == source.Segments[i].Text
            );

            owner = reference is null ? null : unit.Entities.Target(owner, reference);
        }

        return owner;
    }

    private ReferenceModel? ReferenceAmong(Expression collection, VisibleNames names)
    {
        var outer = Enter();
        Use(names);
        var reference = ReferenceOf(collection);
        Leave(outer);

        return reference;
    }

    /// <summary>The row of an item that a <c>let</c> names, or null.</summary>
    public RowSymbol? ItemNamed(Expression expression) =>
        expression.Unwrapped is NameExpression { Segments.Count: 1 } name
        && Row(name.Segments[0].Text) is { IsItem: true } row
            ? row
            : null;

    /// <summary>Whether an item is of a map with a table of its own, which is not read by its key (048).</summary>
    public bool IsOfATable(ItemExpression item) =>
        ReferenceOf(item.Receiver)?.CollectionTable is not null;

    /// <summary>Whether an expression is an item of entities as a whole, which only a result takes.</summary>
    public bool IsWholeItem(Expression expression) =>
        ItemNamed(expression) is not null
        || expression.Unwrapped is ItemExpression item && IsEntityItem(item) && !IsOfATable(item);

    public override bool IsReadValues(Expression collection) =>
        IsCollection(collection) && ReferenceOf(collection)?.Storage is { IsReadByRows: true };

    /// <summary>
    /// Whether <paramref name="call"/> aggregates rows rather than counting a column value collection in the current
    /// row.
    /// </summary>
    public bool IsRowAggregate(AggregateCallExpression call) =>
        !AggregateFunctions.ShapeOf(call.Kind).AcceptsColumnValues
        || !IsValueCollection(call.Argument)
        || IsReadValues(call.Argument);

    public override Operand? SearchValues(CallExpression call) =>
        Collections is null ? RefuseCollection(call) : Collections.Search(call);

    public override Operand? Item(ItemExpression item, IReadOnlyList<NameSegment> path)
    {
        if (!IsCollection(item.Receiver))
        {
            Report(DiagnosticDescriptors.InvalidItemRead, item.Location, ItemRefusals.NotAMap);

            return null;
        }

        if (Collections is null)
        {
            return RefuseCollection(item);
        }

        if (IsOfATable(item))
        {
            return RefuseItemOfATable(item);
        }

        if (!IsEntityItem(item))
        {
            return Collections.Item(item, row => ValueOf(row, item));
        }

        if (path.Count == 0)
        {
            Report(
                DiagnosticDescriptors.InvalidItemRead,
                item.Location,
                "an item of a map of entities is an entity, not a value; read a member of it, as in 'p.titles[key]?.text'"
            );

            return null;
        }

        if (!path[0].IsConditional)
        {
            Report(
                DiagnosticDescriptors.InvalidItemRead,
                path[0].Location,
                $"there may be no item of this key; write '?.{path[0].Text}'"
            );

            return null;
        }

        return Collections.Item(item, row => Member(row, path, item.Location));
    }

    // The path from the row of the item, read as one from any row that may be missing.
    private Operand? Member(RowSymbol row, IReadOnlyList<NameSegment> path, LocationInfo location)
    {
        var name = new NameExpression(
            new EquatableArray<NameSegment>([new NameSegment(row.Name, location), .. path]),
            location
        );

        if (IsKey(name))
        {
            Report(
                DiagnosticDescriptors.SeveralColumnsForOneValue,
                location,
                $"'{path[path.Count - 1].Text}' is an entity key, and one value is expected here; name one of its parts"
            );

            return null;
        }

        return new PredicateTranslator(this).Read(name) is { } value
            ? value with
            {
                Absence = value.Absence | Absence.Possible,
            }
            : null;
    }

    // The value that an element holds of a map that is read from an entity.
    private Operand? ValueOf(RowSymbol row, ItemExpression item)
    {
        var values = (EntityMemberStorage)ReferenceOf(item.Receiver)!.Storage!;
        var member = row.Entity.Model.Properties.First(x => x.Name == values.Member);
        var read = unit.Entities.ColumnOf(row.Entity, member, row.SqlAlias, unit.Convention);

        return new Operand(read, read.Type) { Absence = Absence.Possible };
    }

    public override Operand? Aggregate(AggregateCallExpression call)
    {
        if (Aggregates is null)
        {
            if (WriteQueries is { } queries && queries.Takes(call))
            {
                return queries.Read(call);
            }

            Report(
                DiagnosticDescriptors.AggregateNotAllowedHere,
                call.Location,
                call.Name,
                "a 'mutation'",
                AggregateRefusal.InAMutation
            );

            return null;
        }

        return Aggregates.Read(call);
    }

    public override Operand? Subquery(SubqueryExpression subquery)
    {
        if (Collections is null)
        {
            return RefuseCollection(subquery);
        }

        Report(
            DiagnosticDescriptors.InvalidCollectionUse,
            subquery.Location,
            "a query in parentheses is a collection; select it as a member, or aggregate it"
        );

        return null;
    }

    private Operand? RefuseCollection(Expression expression)
    {
        var refusal = CollectionRefusal.OfAMutation;
        Report(refusal.Descriptor, expression.Location, refusal.Arguments);

        return null;
    }

    public override (Operand Left, Operand Right)? BoundAsText(Operand left, Operand right)
    {
        if (AsTextOf(left, right) is { } rightText)
        {
            return (left, rightText);
        }

        return AsTextOf(right, left) is { } leftText ? (leftText, right) : null;
    }

    // ORM058 names the member and the parameter; other pairs are said by their types.
    public override void Incomparable(
        Operand left,
        Operand right,
        LocationInfo location,
        string problem
    )
    {
        var (member, value) = left.Member is null ? (right, left) : (left, right);

        if (member.Member is null || !IsParameter(value))
        {
            Invalid(location, problem);
            return;
        }

        Report(
            DiagnosticDescriptors.ComparedParameterOfAnotherType,
            location,
            unit.Name,
            member.Member.Name,
            member.TypeName,
            value.Type,
            value.Input!
        );
    }

    // A parameter that is compared with a member of a text or a document type is bound as that type.
    private Operand? AsTextOf(Operand member, Operand value) =>
        member.Member is not null
        && IsParameter(value)
        && BoundAs(value.Sql, member.Type) is { } bound
        && IsBoundAsOneAnother(member.Type, value.Type)
            ? value with
            {
                Sql = bound,
                Type = member.Type,
            }
            : null;

    // The author's parentheses stay around the parameter.
    private static SqlExpr? BoundAs(SqlExpr value, GoodbType type) =>
        value switch
        {
            ParamExpr bind => bind with { Type = type },
            GroupExpr group => BoundAs(group.Inner, type) is { } inner
                ? new GroupExpr(inner)
                : null,
            _ => null,
        };

    private bool IsParameter(Operand value) =>
        value.Input is { } name && unit.Parameters.Any(x => x.Name == name);

    // A character is no document, so it is never bound as one.
    private static bool IsBoundAsOneAnother(GoodbType member, GoodbType value) =>
        IsTextOrDocument(member)
        && IsTextOrDocument(value)
        && !(member.IsJson && value == GoodbType.Char);

    private static bool IsTextOrDocument(GoodbType type) => type.IsText || type.IsJson;

    public override bool EndsInValueMember(NameExpression name)
    {
        var segments = name.Segments;

        if (segments.Count < 2)
        {
            return false;
        }

        var last = segments[segments.Count - 1];
        var isMember = IsValueMember(segments);

        // That of an extension takes its place where it is found (106).
        if (isMember)
        {
            unit.Names?.Add(last.Location, last.Text, NameKind.BuiltinMember);
        }

        return isMember;
    }

    // 'alias.Length' is a member of the row or nothing; after a binding, it is the length of its text, and after a
    // record that of the text of a member.
    private bool IsLength(EquatableArray<NameSegment> segments) =>
        Row(segments[0].Text) is null && RecordNamed(segments[0].Text) is not null
            ? segments.Count == 3
        : Row(segments[0].Text) is not { } row
            ? segments.Count == 2
                && (
                    unit.Bindings.ContainsKey(segments[0].Text)
                    || _names.Lets.ContainsKey(segments[0].Text)
                )
        : segments.Count > 2 && PathOf(row, segments) is null;

    // The names of the parts of a date are also good names of members, so what comes before one has to be a value, and
    // the whole path no member (093).
    private bool IsOfAValue(EquatableArray<NameSegment> segments)
    {
        var first = segments[0].Text;
        var before = new EquatableArray<NameSegment>([.. segments.Take(segments.Count - 1)]);

        // 's.at.date.year': what comes before is such a member itself.
        if (
            before.Count > 1
            && MayBeMemberOfAValue(before[before.Count - 1].Text)
            && IsOfAValue(before)
        )
        {
            return true;
        }

        if (Row(first) is { } row)
        {
            return segments.Count > 2
                && PathOf(row, segments) is null
                && ColumnsAlong(row, segments) is null
                && ComputedAt(row, segments) is null
                && (
                    PathOf(row, before) is not null
                    || ComputedAt(row, before) is not null
                    || ColumnsAlong(row, before) is { IsReference: false }
                );
        }

        if (RecordNamed(first) is { } source)
        {
            return segments.Count == 3
                && source.Record.Members.Any(x => x.Name == segments[1].Text);
        }

        if (Group(first) is { } group)
        {
            // 'g.edition.day.year' reads a part of a composite key, and a member of that.
            return group.Keys.TryGetValue(segments[1].Text, out var key)
                && (
                    key.Value.Key is null
                        ? segments.Count == 3
                        : segments.Count > 3
                            && _groupKeyPaths.IsPart(key, before)
                            && !_groupKeyPaths.IsPart(key, segments)
                );
        }

        if (GroupShape(first) is { } shape)
        {
            return segments.Count == 3
                && shape.Fields.TryGetValue(segments[1].Text, out var field)
                && field.Value.Key is null;
        }

        return segments.Count == 2
            && !IsKeyName(first)
            && (unit.Bindings.ContainsKey(first) || _names.Lets.ContainsKey(first));
    }

    private NavigationPath? PathOf(RowSymbol row, EquatableArray<NameSegment> segments) =>
        NavigationPath.Resolve(
            row.Entity,
            [.. segments.Skip(1).Select(x => x.Text)],
            unit.Entities,
            unit.Convention,
            out _
        );

    /// <summary>Whether an expression reads a member of another entity through a reference of the row.</summary>
    public bool Navigates(Expression expression) =>
        expression
            .DescendantsAndSelf()
            .OfType<NameExpression>()
            .Select(x => WithoutValueMembers(x.Segments))
            .Any(x =>
                x.Count > 2
                && unit.Root.Model.References.Any(r => r.Name == x[1].Text)
                // The columns of a composite reference are read from the row itself, and so is the foreign key that a
                // part of it is compared by (045); written anywhere else, such a part is refused.
                && !(
                    Row(x[0].Text) is { IsRoot: true } row
                    && ColumnsAlong(row, x) is { Hops.Count: 0 }
                )
            );

    // The path that is read of the database: 'b.slot.at.year' reads 'b.slot.at' (093).
    private EquatableArray<NameSegment> WithoutValueMembers(EquatableArray<NameSegment> segments)
    {
        var path = segments;

        while (path.Count > 2 && IsValueMember(path))
        {
            path = new EquatableArray<NameSegment>([.. path.Take(path.Count - 1)]);
        }

        return path;
    }

    private bool IsValueMember(EquatableArray<NameSegment> segments)
    {
        var last = segments[segments.Count - 1].Text;

        return last == MethodCatalog.Length
            ? IsLength(segments)
            : MayBeMemberOfAValue(last) && IsOfAValue(segments);
    }

    // Of some value: the type of this one is known once it is read.
    private bool MayBeMemberOfAValue(string name) =>
        MethodCatalog.MomentMember(name) is not null || HasComputedMember(name);

    private bool HasComputedMember(string name) =>
        unit.Entities.Functions.Written.Members.HasOneNamed(name);

    public override bool DeclaresFunction(string name) =>
        unit.Entities.Functions.Find(unit.Module, name) is not null
        // A migration calls the functions of its module in defaults alone, and says so of any other call.
        || unit.Entities.DefaultFunctions(unit.Module, name) is not null
        || unit.Entities.Functions.Written.Find(unit.Module, name) is not null;

    public override Operand? DatabaseCall(
        FunctionExpression call,
        PredicateTranslator translator
    ) => Calls(translator).Translate(call);

    /// <summary>The call that is a command by itself (110), or null after reporting why it cannot be sent.</summary>
    public DatabaseCallExpr? Command(FunctionExpression call) =>
        Calls(new PredicateTranslator(this)).Command(call);

    private FunctionCallTranslator Calls(PredicateTranslator translator) =>
        new(this, translator, Site);

    /// <inheritdoc />
    public override void SaysMember(LocationInfo location, WrittenFunction member) =>
        unit.Names?.ComputedMember(location, member.MemberName, member.Location);

    /// <inheritdoc />
    public override Operand? ReadOnce(
        string name,
        System.Func<Operand?> read,
        System.Action<string> refuse,
        System.Func<Operand, bool>? isReadAgain = null
    )
    {
        // What is computed once comes before what is joined for the rest of the clause.
        var around = Joins;
        var joins = new List<SqlJoin>();
        Joins = joins;
        var value = read();
        Joins = around;

        if (value is null)
        {
            return null;
        }

        if (!SqlInspect.MayChange(value.Sql) || isReadAgain?.Invoke(value) == false)
        {
            Joins.AddRange(
                joins.Where(x => Joins.All(kept => kept.Target.Alias != x.Target.Alias)).ToList()
            );

            return value;
        }

        if (
            !IsSkippable
            && BlockDepth == 0
            && Guards.Count == 0
            && !IsInsideGroupAggregate
            && Held(name, value, joins) is { } held
        )
        {
            return held;
        }

        return base.ReadOnce(name, () => value, refuse);
    }

    /// <summary>
    /// The value of a <c>let</c> before the <c>from</c> (107), read among what is around that query: written in its place
    /// where that is the same value each time, and else computed once for the statement, or for each row of the loop around.
    /// </summary>
    public Operand? ReadBeforeLoop(LetClause let)
    {
        var around = Joins;
        var joins = new List<SqlJoin>();
        Joins = joins;
        var value = new PredicateTranslator(this).ReadWhole(let.Value);
        Joins = around;

        if (value is null)
        {
            return null;
        }

        var calls = SqlInspect.CallsDatabase(value.Sql);
        var mayChange = SqlInspect.CallsImpure(value.Sql);

        if (IsHeldForTheStatement(value, joins, calls, mayChange))
        {
            return Collections!.HoldValue(let.Name, value);
        }

        if (IsInLoop && calls)
        {
            var held = HeldInLoop(let, value, joins);

            if (held is not null || mayChange)
            {
                return held;
            }
        }

        Joins.AddRange(
            joins.Where(x => Joins.All(kept => kept.Target.Alias != x.Target.Alias)).ToList()
        );

        return
            value.Key is not null
            || let.Value.Unwrapped is LiteralExpression or ParameterExpression or NameExpression
            ? value
            : value with
            {
                Sql = new GroupExpr(value.Sql),
            };
    }

    // What is the same each time (111) is held so that it is computed once, which a view leaves to who reads it.
    private bool IsHeldForTheStatement(
        Operand value,
        IReadOnlyList<SqlJoin> joins,
        bool calls,
        bool mayChange
    )
    {
        if (!IsInLoop && mayChange)
        {
            return true;
        }

        if (unit.IsOfAView)
        {
            return false;
        }

        if (!IsInLoop)
        {
            return calls
                || SqlInspect.MayChange(value.Sql)
                || SqlInspect.ComputesFromHeld(value.Sql);
        }

        // Under a 'when' the statement may be sent without the parameters of the value, which then goes with the clause.
        return Guards.Count == 0
            && !calls
            && SqlInspect.ComputesFromHeld(value.Sql)
            && ReadsNoRow(value, joins);
    }

    private static bool ReadsNoRow(Operand value, IReadOnlyList<SqlJoin> joins) =>
        joins.Count == 0
        && !SqlInspect.Any(
            value.Sql,
            static x => x is ColumnExpr or AggregateExpr || SqlInspect.IsSubqueryNode(x)
        );

    // Null where it has no place, which is an error for what may be another value each time.
    private Operand? HeldInLoop(LetClause let, Operand value, IReadOnlyList<SqlJoin> joins)
    {
        var values = ValuesOfTheLoop;

        var held = IsReadApart
            ? values?.HoldApart(let.Name, value, joins)
            : values?.Hold(let.Name, value, joins);

        if (held is null && SqlInspect.CallsImpure(value.Sql))
        {
            Report(
                DiagnosticDescriptors.ArgumentNotHeld,
                let.Location,
                $"'{let.Name}' calls a function of the database, and is one value for each row around its query; there is no place here to compute it once. Name it with a 'let' after the 'from' around, or pass it as a parameter"
                    + PureAdvice.For(SqlInspect.KeptByPure(value.Sql))
            );
        }

        return held;
    }

    /// <inheritdoc />
    public override bool AcceptsUnread(System.Func<Operand?> read) =>
        ReadApart(() => base.AcceptsUnread(read));

    private Operand? Held(string name, Operand value, IReadOnlyList<SqlJoin> joins) =>
        _readsApart > 0
            ? Computed?.HoldApart(name, value, joins)
            : Computed?.Hold(name, value, joins);

    public override bool IsListOf(string parameter, string element) =>
        unit.Parameters.Any(x => x.Name == parameter && x.IsList && x.DslType == element);

    public override Operand? Parameter(ParameterExpression parameter) =>
        Declared(parameter) switch
        {
            null => null,
            { EntityTypeLocation: not null } declared => KeyOf(declared),
            { IsList: true } => Refuse(
                parameter,
                $"'{parameter.Name}' is a list; it is only written after 'in' and 'not in'"
            ),
            { Record: not null } => RefuseRecord(
                parameter.Location,
                $"'{parameter.Name}' holds a record; write one of its members, or write it to a collection of it"
            ),
            var declared => Bound(declared),
        };

    public override Operand? ListParameter(ParameterExpression parameter) =>
        Declared(parameter) switch
        {
            null => null,
            { IsList: false } declared => Refuse(parameter, NotAList(declared)),
            { MayBeMissing: true } when !IsKnownToBeThere(parameter.Name) => RefuseMissingList(
                parameter
            ),
            var declared => Bound(declared),
        };

    // A key that is there has all its parts, so the first of them says it alone. A list has no one value to ask, and a
    // database does not know the type of one that is missing, so that C# says it.
    public override Operand? Presence(ParameterExpression parameter)
    {
        if (Declared(parameter) is not { } declared)
        {
            return null;
        }

        if (declared.IsList)
        {
            return Bind(new PresenceInput(declared.Name), GoodbType.Bool);
        }

        if (declared.EntityTypeLocation is null)
        {
            return Parameter(parameter);
        }

        var entity = KeyEntityOf(declared.Name)!;

        var keyType = unit.Entities.KeyTypeOf(entity, declared.KeyParts, unit.Convention, out _);

        return keyType is { Parts.Count: > 0 }
            ? PartOf(keyType.Parts[0], PartInput(declared))
            : null;
    }

    private System.Func<ReferenceKeyPart, SqlInput> PartInput(QueryParameter declared) =>
        part =>
            unit.InputOfParameter(
                declared.Name,
                readsValue: declared.MayBeMissing && IsGuarded(declared.Name),
                part,
                isGuarded: IsGuarded(declared.Name)
            );

    // The name was found when the parameters of the unit were typed.
    private Operand? KeyOf(QueryParameter declared)
    {
        var entity = KeyEntityOf(declared.Name)!;
        var keyType = unit.Entities.KeyTypeOf(entity, declared.KeyParts, unit.Convention, out _);

        return Held(entity, keyType, PartInput(declared)) is { } held
            ? held with
            {
                Input = declared.Name,
                Absence = AbsenceOf(declared),
            }
            : null;
    }

    private static string NotAList(QueryParameter declared) =>
        ValueCollectionType.Of(declared.DslType) is { } collection
            ? $"'{declared.Name}' is a {collection.Name}; 'in' takes a list, as 'List<String>' is one"
            : $"'{declared.Name}' is not a list; declare it as 'List<{declared.DslType}>'";

    private QueryParameter? Declared(ParameterExpression parameter)
    {
        var declared = unit.Parameters.FirstOrDefault(x => x.Name == parameter.Name);

        if (declared is not null)
        {
            return declared;
        }

        if (unit.Bindings.ContainsKey(parameter.Name))
        {
            Invalid(
                parameter.Location,
                $"'{parameter.Name}' is a 'with' binding; 'in' takes a list in brackets or a list parameter"
            );
        }
        else
        {
            ReportUnknown(parameter.Name, parameter.Location);
        }

        return null;
    }

    /// <summary>Reports a name that is no parameter and no binding, with what was most likely meant.</summary>
    public void ReportUnknown(string name, LocationInfo location)
    {
        if (_names.Rows.ContainsKey(name) || GroupShape(name) is not null)
        {
            Invalid(location, $"'{name}' is a row; compare one of its members");
        }
        else if (ReadsRow && unit.HasMember(name))
        {
            Report(DiagnosticDescriptors.UnqualifiedMember, location, name, unit.Alias);
        }
        else
        {
            var suggestion =
                _names.Let(name) is not null
                    ? $"; '{name}' is a 'let', and what stands here is a parameter or a number"
                : ClosestName.To(name, NamesInScope()) is { } closest
                    ? $"; did you mean '{closest}'?"
                : string.Empty;

            Report(DiagnosticDescriptors.UnknownName, location, unit.Name, name, suggestion);
        }
    }

    // What a name alone can stand for, then the members of the row, each spelled as it is written.
    private IEnumerable<(string Name, string Spelled)> NamesInScope()
    {
        var names = unit
            .Parameters.Select(x => x.Name)
            .Concat(unit.Bindings.Keys)
            .Concat(_names.Lets.Keys);

        var members = ReadsRow
            ? unit.Root.Model.Properties.Select(x => (x.Name, $"{unit.Alias}.{x.Name}"))
            : [];

        return names.Select(x => (x, x)).Concat(members);
    }

    public override bool ReportsSelfComparison(
        Expression left,
        Expression right,
        string comparison,
        LocationInfo location
    )
    {
        if (!left.IsSameAs(right))
        {
            return false;
        }

        var name = left.Unwrapped switch
        {
            ParameterExpression x => x.Name,
            NameExpression x => x.Path,
            _ => null,
        };

        Report(
            DiagnosticDescriptors.ComparedWithItself,
            location,
            name is null ? "An expression" : $"'{name}'",
            MemberHint(name, comparison)
        );

        return true;
    }

    // The comparison with the alias, when the name is also that of a member of the row.
    private string MemberHint(string? name, string comparison)
    {
        if (name is null || !ReadsRow || !unit.HasMember(name))
        {
            return string.Empty;
        }

        var member = $"{unit.Alias}.{name}";

        var meant = comparison.StartsWith(".", System.StringComparison.Ordinal)
            ? $"{member}{comparison}({name})"
            : $"{member} {comparison} {name}";

        return $"; a member is read through its alias, as in '{meant}'";
    }

    private Operand? Refuse(ParameterExpression parameter, string message)
    {
        Invalid(parameter.Location, message);
        return null;
    }

    public override string? ConstantText(Operand operand) =>
        operand.Sql is ParamExpr parameter
        && _binds[parameter.Index - 1].Input is TextConstant constant
            ? constant.Text
            : null;

    // A binding may turn into the value that the caller gave to its statement (CallerValues).
    public override bool TryJudgeZoneBeforeSend(Operand zone)
    {
        if (
            zone.Sql is not ParamExpr parameter
            || _binds[parameter.Index - 1]
                is not { Input: ParameterInput or SessionInput or BindingInput } bind
        )
        {
            return false;
        }

        _binds[parameter.Index - 1] = bind with { NamesTimeZone = true };

        return bind.Input is not BindingInput;
    }

    private Operand Bound(QueryParameter declared)
    {
        var type = GoodbType.From(declared.DslType);

        var input = InputOf(declared, type) with
        {
            IsAskedForInSql = declared.IsList && IsAskedForInSql(declared),
        };

        return Bind(input, type, declared.IsList) with
        {
            Input = declared.Name,
            Scalar = declared.Scalar,
            Absence = AbsenceOf(declared),
        };
    }

    // Under the 'when' that names it, one of a value type is there and is read as its value.
    private ParameterInput InputOf(QueryParameter declared, GoodbType type)
    {
        var isGuarded = IsGuarded(declared.Name);

        return unit.InputOfParameter(
            declared.Name,
            readsValue: declared.MayBeMissing
                && isGuarded
                && !declared.IsList
                && !type.IsHeldByReference,
            isGuarded: isGuarded
        );
    }

    /// <summary>
    /// Reads a clause under its <c>when</c>. One of a query inside another clause is part of that clause, and of its
    /// <c>when</c>.
    /// </summary>
    public T Under<T>(OmissibleClause clause, System.Func<T> read)
    {
        var (guards, around) = (Guards, Clause);
        Guards = [.. guards.Concat(clause.Guards).Distinct()];
        Clause = clause;
        var result = read();
        Guards = guards;
        Clause = around;

        return result;
    }

    /// <summary>
    /// The parameter of the bound of a page, which is bound only for the <c>when</c> of that bound. A database takes no missing
    /// bound, whatever a condition around has shown (#423).
    /// </summary>
    public Operand? BoundOfPage(ParameterExpression parameter, IReadOnlyList<string> guards)
    {
        var (own, around) = (Guards, GuardsAround);
        var shown = Shown;
        Guards = guards;
        GuardsAround = own;
        Shown = [];
        var operand = AfterTheFilter(FilterPresence.Nothing, () => Parameter(parameter));
        Shown = shown;
        Guards = own;
        GuardsAround = around;

        return operand;
    }

    /// <summary>Whether a <c>when</c> of the clause, or of one around it, names the parameter.</summary>
    public bool IsGuarded(string parameter) =>
        Guards.Contains(parameter) || GuardsAround.Contains(parameter);

    // Only a 'when' is asked in C#, before the value is bound. What a condition shows is known in the SQL alone.
    private bool IsKnownToBeThere(string parameter) =>
        IsGuarded(parameter) || IsShownAnywhere(parameter);

    /// <summary>Reads what comes after the <c>where</c> of the command, which has shown <paramref name="presence"/>.</summary>
    public T AfterTheFilter<T>(FilterPresence presence, System.Func<T> read)
    {
        var around = _filtered;
        _filtered = presence;
        var result = read();
        _filtered = around;

        return result;
    }

    /// <summary>Whether a condition around what is read, or the <c>where</c> of the command, has shown that the parameter is there.</summary>
    public bool IsShownAnywhere(string parameter) =>
        IsShown(parameter) || _filtered.Parameters.Contains(parameter);

    private bool IsAskedForInSql(QueryParameter declared) =>
        declared.MayBeMissing && !IsGuarded(declared.Name) && IsShownAnywhere(declared.Name);

    private Absence AbsenceOf(QueryParameter declared) =>
        !declared.MayBeMissing || IsGuarded(declared.Name) ? Absence.None
        : IsShown(declared.Name) ? Absence.Shown
        : IsShownAnywhere(declared.Name) ? Absence.ShownByFilter
        : Absence.Of(declared.Name);

    public override bool MayBeMissing(ParameterExpression parameter) =>
        unit.MayBeMissing(parameter.Name) && !IsGuarded(parameter.Name);

    public override bool RefusesMissing(Operand operand, LocationInfo location)
    {
        if (operand.Absence.Parameter is not { } name)
        {
            return false;
        }

        ReportMissing(name, location);

        return true;
    }

    /// <summary>
    /// <see cref="RefusesMissing"/> for the bound of a page, which only its <c>when</c> shows to be there.
    /// </summary>
    public bool RefusesMissingBound(Operand operand, LocationInfo location)
    {
        if (operand.Absence.Parameter is not { } name)
        {
            return false;
        }

        ReportMissing(name, location, isBound: true);

        return true;
    }

    private void ReportMissing(string name, LocationInfo location, bool isBound = false)
    {
        if (IsLeftToTheClause(name))
        {
            return;
        }

        var problem = isBound
            ? $"and a page has no missing bound; {WayToBoundAPage(name)}"
            : $"and a missing value is neither compared nor searched for; give it one with '??'{OtherWaysToRead(name)}";

        InvalidWithoutWhen(name, location, $"'{name}' may be missing, {problem}");
    }

    // What was made of the value before the clause or the condition stays without one, whatever those say. What a record leaves
    // out is no parameter. A write has no 'when', and neither has a query inside it (104, 112).
    private string OtherWaysToRead(string name)
    {
        if (IsKnownToBeThere(name) || !unit.MayBeMissing(name))
        {
            return string.Empty;
        }

        var condition =
            $", read it where a condition has shown that it is there, as in '{name} is not null && …'";

        return unit.TakesRecords
            ? condition
            : $"{condition}, or, to leave a filter of a query out, write 'when {name}'";
    }

    // A write has no 'when', and neither has a query inside it (104, 112).
    private string WayToBoundAPage(string name) =>
        unit.TakesRecords
            ? "declare it without '?'"
            : $"to leave the clause out without it, write 'when {name}'";

    private Operand? RefuseMissingList(ParameterExpression parameter)
    {
        if (!IsLeftToTheClause(parameter.Name))
        {
            InvalidWithoutWhen(
                parameter.Name,
                parameter.Location,
                $"'{parameter.Name}' may be missing, and a missing list is not looked in; read it where a condition has shown that it is there, as in '{parameter.Name} is not null && …', or, to leave a filter of a query out, in a clause with 'when {parameter.Name}'"
            );
        }

        return null;
    }

    // One that is null when left out is asked for by its clause as a whole, which shows what to write (ORM061).
    private bool IsLeftToTheClause(string name) =>
        !IsGuarded(name) && unit.IsNullByDefault(name) && Clause?.Needs(name) == true;

    private void InvalidWithoutWhen(string name, LocationInfo location, string message) =>
        Report(
            new DiagnosticInfo(
                DiagnosticDescriptors.InvalidOperand,
                location,
                new EquatableArray<string>([message])
            )
            {
                MayWaitForWhen = Clause is not null && !IsGuarded(name),
            }
        );

    public override void RequireListed(PropertyModel member, Expression value)
    {
        if (unit.Entities.IsOfAnExternalEntity(member))
        {
            return;
        }

        foreach (var (literal, isNegated) in WrittenIn(value))
        {
            if (isNegated || ListedValues.Refusal(member, literal.Text) is not { } refusal)
            {
                continue;
            }

            Report(
                DiagnosticDescriptors.ValueNotListed,
                literal.Location,
                Quoted(literal),
                member.Name,
                refusal.Listed,
                refusal.Meant is { } meant ? $"; did you mean {meant}?" : string.Empty
            );
        }
    }

    public override void RequireFitting(PropertyModel member, Expression value)
    {
        if (unit.Entities.IsOfAnExternalEntity(member))
        {
            return;
        }

        foreach (var (literal, isNegated) in WrittenIn(value))
        {
            var sign = isNegated ? "-" : string.Empty;
            var isText = literal.Kind == LiteralKind.Text;

            if (TypeSizeRules.ValueFault(member, sign + literal.Text, isText) is { } fault)
            {
                Report(
                    DiagnosticDescriptors.RuleAgainstTypeSize,
                    literal.Location,
                    sign + Quoted(literal),
                    member.Name,
                    fault
                );
            }
        }
    }

    public override Operand Literal(LiteralExpression literal, GoodbType type) =>
        Bind(ConstantInput.Written(literal.Text, type), type) with
        {
            IsLiteral = true,
        };

    // A text that is no Uuid, date, time or document is told the form of one.
    public override void Refused(
        LiteralExpression literal,
        GoodbType? expected,
        PropertyModel? member
    )
    {
        if (literal.Kind == LiteralKind.Text && expected is { IsJson: true } json)
        {
            Report(
                DiagnosticDescriptors.JsonLiteralForm,
                literal.Location,
                literal.Text,
                JsonDocumentText.HowToWrite(json.Name)
            );

            return;
        }

        if (literal.Kind == LiteralKind.Text && FormRefusal(expected) is { } descriptor)
        {
            Report(descriptor, literal.Location, literal.Text);
            return;
        }

        base.Refused(literal, expected, member);
    }

    public override void Unsupported(
        PropertyModel? member,
        GoodbType type,
        ComparisonOperator comparison,
        LocationInfo location
    ) => Report(ValueComparison.Unsupported(unit.Name, location, member?.Name, type, comparison));

    // A query in parentheses is always rows, also with 'take 1'.
    private static string ExampleOfOneValue(Expression collection) =>
        collection.Unwrapped is SubqueryExpression { Query: { ReadsQueries: false } query }
            ? $", as 'max(from {query.Alias} in {query.Source} select {(query.Select.Value as NameExpression)?.Path ?? "…"})'"
            : string.Empty;

    private Operand? Bare(NameSegment segment)
    {
        if (Group(segment.Text) is { } group)
        {
            unit.Names?.Add(segment.Location, segment.Text, NameKind.GroupAlias, group.Declaration);

            Report(
                DiagnosticDescriptors.InvalidGroupScopeUse,
                segment.Location,
                $"cannot use group '{group.Name}' as a value; read its keys ('{group.Name}.…') or aggregate it with 'count({group.Name})' or 'sum(from {NameOfNewRow()} in {group.Name} select …)'"
            );

            return null;
        }

        if (Let(segment.Text) is { } let)
        {
            unit.Names?.Add(segment.Location, segment.Text, NameKind.Let, let.Declaration);

            if (let.Value is null && let.Collection is not null)
            {
                Report(
                    DiagnosticDescriptors.InvalidCollectionUse,
                    segment.Location,
                    $"'{segment.Text}' is a collection; select it as a member, or aggregate it"
                        + ExampleOfOneValue(let.Collection)
                );
            }

            return let.Value;
        }

        if (ReportIfPreGroup(segment))
        {
            return null;
        }

        if (unit.Bindings.TryGetValue(segment.Text, out var binding))
        {
            unit.Names?.Add(
                segment.Location,
                segment.Text,
                NameKind.Binding,
                unit.BindingLocations?.TryGetValue(segment.Text, out var declared) is true
                    ? declared
                    : null
            );

            if (binding is { Entity: { } keyed })
            {
                var keyType = unit.Entities.KeyTypeOf(keyed, default, unit.Convention, out _);

                return
                    Held(keyed, keyType, part => unit.InputOfBinding(segment.Text, part))
                        is { } parts
                    ? parts with
                    {
                        Input = segment.Text,
                        Absence = Absence.If(binding.IsNullable),
                    }
                    : null;
            }

            if (binding is { } held)
            {
                return Bind(unit.InputOfBinding(segment.Text), held.Type) with
                {
                    Input = segment.Text,
                    Scalar = held.Scalar,
                    Absence = Absence.If(held.IsNullable),
                };
            }

            Invalid(segment.Location, $"the result of '{segment.Text}' is not a single value");
        }
        else if (RowsBelow.Contains(segment.Text))
        {
            ReportUndeclared(segment);
        }
        else
        {
            ReportUnknown(segment.Text, segment.Location);
        }

        return null;
    }

    /// <summary>Binds a value of its own parameter and returns its number.</summary>
    public int Add(SqlInput input, GoodbType type)
    {
        _binds.Add(new SqlBind(input, type, Guards));

        return _binds.Count;
    }

    private Operand Bind(SqlInput input, GoodbType type, bool isList = false) =>
        new(new ParamExpr(Number(input, type, isList), type), type)
        {
            Converted = input.Converted?.Type,
        };

    // A value under a condition that can be left out is bound at each use: its parameter may not be there for another.
    private int Number(SqlInput input, GoodbType type, bool isList)
    {
        if (Guards.Count == 0 && _numbers.TryGetValue((input, type, isList), out var number))
        {
            return number;
        }

        _binds.Add(new SqlBind(input, type, Guards, isList));

        if (Guards.Count == 0)
        {
            _numbers.Add((input, type, isList), _binds.Count);
        }

        return _binds.Count;
    }

    private static DiagnosticDescriptor? FormRefusal(GoodbType? expected) =>
        expected?.Name switch
        {
            "Uuid" => DiagnosticDescriptors.UuidLiteralForm,
            "DateTime" => DiagnosticDescriptors.DateTimeLiteralForm,
            "LocalDateTime" => DiagnosticDescriptors.LocalDateTimeLiteralForm,
            "Date" => DiagnosticDescriptors.DateLiteralForm,
            "Time" => DiagnosticDescriptors.TimeLiteralForm,
            _ => null,
        };

    // The values that an expression is, alone or as a branch of a choice, and whether a '-' stands before each.
    private static IEnumerable<(LiteralExpression Literal, bool IsNegated)> WrittenIn(
        Expression value
    ) =>
        value switch
        {
            GroupedExpression group => WrittenIn(group.Inner),
            ChoiceExpression choice => WrittenIn(choice.Then).Concat(WrittenIn(choice.Otherwise)),
            CoalesceExpression coalesce => WrittenIn(coalesce.Left)
                .Concat(WrittenIn(coalesce.Right)),
            NegationExpression { Operand: LiteralExpression literal } => [(literal, true)],
            LiteralExpression literal => [(literal, false)],
            _ => [],
        };

    private static string Quoted(LiteralExpression literal) =>
        literal.Kind == LiteralKind.Text ? $"\"{literal.Text}\"" : literal.Text;

    /// <summary>
    /// Opaque transactional rollback mark capturing parameter binds, map items, and grouped-stage mutations (087).
    /// </summary>
    internal readonly struct ScopeCheckpoint
    {
        private readonly UnitScope? _owner;
        private readonly int _binds;
        private readonly int _groupMutations;

        private ScopeCheckpoint(UnitScope owner, int binds, int groupMutations)
        {
            _owner = owner;
            _binds = binds;
            _groupMutations = groupMutations;
        }

        internal void Restore(UnitScope scope)
        {
            if (!ReferenceEquals(_owner, scope))
            {
                throw new System.InvalidOperationException(
                    "Checkpoint does not belong to this scope."
                );
            }

            scope.Restore(_binds, _groupMutations);
        }

        internal static ScopeCheckpoint Capture(UnitScope scope) =>
            new(scope, scope._binds.Count, scope._groupStages.Mark);
    }

    /// <summary>
    /// Opaque snapshot of the active lexical scope, join target, nesting depth, and group aggregate state saved by
    /// <see cref="Enter"/>, <see cref="EnterGroupAggregate"/>, or <see cref="EnterNestedBlock"/> (087).
    /// </summary>
    internal readonly struct ScopeFrame
    {
        private readonly UnitScope? _owner;
        private readonly VisibleNames _names;
        private readonly HashSet<string> _takenAliases;
        private readonly ImmutableDictionary<string, int> _aliasDepths;
        private readonly List<SqlJoin> _joins;
        private readonly int _blockDepth;
        private readonly Stage? _openGroupedStage;
        private readonly int? _groupAggregateDepth;
        private readonly RowLoop? _loop;
        private readonly ImmutableList<RowLoop> _loopsAround;

        private ScopeFrame(
            UnitScope owner,
            VisibleNames names,
            HashSet<string> takenAliases,
            ImmutableDictionary<string, int> aliasDepths,
            List<SqlJoin> joins,
            int blockDepth,
            Stage? openGroupedStage,
            int? groupAggregateDepth,
            RowLoop? loop,
            ImmutableList<RowLoop> loopsAround
        )
        {
            _owner = owner;
            _names = names;
            _takenAliases = takenAliases;
            _aliasDepths = aliasDepths;
            _joins = joins;
            _blockDepth = blockDepth;
            _openGroupedStage = openGroupedStage;
            _groupAggregateDepth = groupAggregateDepth;
            _loop = loop;
            _loopsAround = loopsAround;
        }

        /// <summary>The aliases of the rows that are around what was entered.</summary>
        internal IEnumerable<string> Aliases => _takenAliases;

        /// <summary>The same, with other names.</summary>
        internal ScopeFrame Among(VisibleNames names) =>
            new(
                _owner!,
                names,
                _takenAliases,
                _aliasDepths,
                _joins,
                _blockDepth,
                _openGroupedStage,
                _groupAggregateDepth,
                _loop,
                _loopsAround
            );

        internal void Restore(UnitScope scope)
        {
            if (!ReferenceEquals(_owner, scope))
            {
                throw new System.InvalidOperationException(
                    "Scope frame does not belong to this scope."
                );
            }

            scope.RestoreFrame(
                _names,
                _takenAliases,
                _aliasDepths,
                _joins,
                _blockDepth,
                _openGroupedStage,
                _groupAggregateDepth,
                _loop,
                _loopsAround
            );
        }

        internal static ScopeFrame Capture(UnitScope scope) =>
            new(
                scope,
                scope._names,
                scope._takenAliases,
                scope._aliasDepths,
                scope.Joins,
                scope.BlockDepth,
                scope._openGroupedStage,
                scope._groupAggregateDepth,
                scope.Loop,
                scope.LoopsAround
            );
    }
}

/// <summary>A name for a row: the root, a joined row, or the row of a query in parentheses.</summary>
/// <param name="Name">The name as it is written.</param>
/// <param name="SqlAlias">The alias of its source in the statement.</param>
/// <param name="Entity">What the row is of.</param>
/// <param name="IsRoot">Whether it is the row the statement is about.</param>
/// <param name="IsOptional">Whether there may be no such row, as after a left join.</param>
internal sealed record RowSymbol(
    string Name,
    string SqlAlias,
    CatalogEntity Entity,
    bool IsRoot = false,
    bool IsOptional = false
)
{
    /// <summary>Where the name is declared.</summary>
    public LocationInfo? Declaration { get; init; }

    /// <summary>Whether it is the row of an item of a map (047), which a result can take whole.</summary>
    public bool IsItem { get; init; }
}

/// <summary>A name given by <c>let</c>.</summary>
/// <param name="Value">What it holds, or null for a collection, for one that nothing reads and for one that is wrong.</param>
/// <param name="Collection">What a collection is, to be read wherever it is used.</param>
/// <param name="ReadsRow">Whether it depends on a row.</param>
internal sealed record LetSymbol(Operand? Value, Expression? Collection, bool ReadsRow)
{
    /// <summary>Where the name is declared.</summary>
    public LocationInfo? Declaration { get; init; }

    /// <summary>The names a collection was named among, which it is read with.</summary>
    public VisibleNames? Among { get; init; }

    /// <summary>The type of its value as an editor shows it, where the value may not be kept.</summary>
    public string? Type { get; init; }

    /// <summary>What it is where it is only checked (103), or null where that is its value.</summary>
    public CheckedValue? Checked { get; init; }
}

/// <summary>
/// What a <c>let</c> is where nothing is written (103), as in an argument that no body reads: what it would be if it were
/// read more than once, whatever the statement reads of it.
/// </summary>
/// <param name="Written">The value, written wherever it is read, as it is among the groups of an open stage.</param>
/// <param name="Held">The value, computed once.</param>
/// <param name="GroupedIn">The stage of groups that it is of, or null.</param>
internal sealed record CheckedValue(Operand Written, Operand Held, Stage? GroupedIn)
{
    /// <summary>What it is in the clause that is read now: a stage that is closed has it as a column.</summary>
    public Operand Now => GroupedIn is { IsClosed: false } ? Written : Held;
}

/// <summary>The one value a <c>with</c> binding holds, as an expression reads it.</summary>
internal sealed record BindingValue(GoodbType Type, bool IsNullable)
{
    /// <summary>The entity whose composite key the binding holds, or null for a binding of one value.</summary>
    public CatalogEntity? Entity { get; init; }

    /// <summary>The entity whose primary key the binding holds, of one value or of several, or null (086).</summary>
    public CatalogEntity? KeyOf { get; init; }

    /// <summary>The alias of the row of the command that is bound.</summary>
    public string Alias { get; init; } = string.Empty;

    /// <summary>The C# type of the user that the value has (045), or null.</summary>
    public CSharpType? CSharp { get; init; }

    /// <summary>The scalar that it is declared with, with a C# type or without, or null (092).</summary>
    public string? Scalar { get; init; }
}

/// <summary>A computed member of a row (106) that a name ends at.</summary>
/// <param name="Member">The member.</param>
/// <param name="CanBeMissing">Whether there may be no such row, for its alias or for a reference on the way.</param>
/// <param name="Declarations">Where each reference on the way is declared.</param>
internal sealed record ComputedRead(
    FunctionInModule Member,
    bool CanBeMissing,
    IReadOnlyList<LocationInfo?> Declarations
);

/// <summary>The row that a path ends at.</summary>
/// <param name="First">The row that the path starts from.</param>
/// <param name="Hops">The references followed from it.</param>
/// <param name="Entity">The entity of the last one.</param>
internal sealed record ReachedRow(
    RowSymbol First,
    IReadOnlyList<NavigationHop> Hops,
    CatalogEntity Entity
);

/// <summary>The columns of a reference that a name reads from the row that refers.</summary>
/// <param name="Hops">The references followed to the row that holds them.</param>
/// <param name="Reference">The reference, to a key of one member or of several.</param>
/// <param name="Entity">The entity that the columns are read as a key of, or that declares the value.</param>
/// <param name="Columns">The columns read.</param>
/// <param name="Member">The value member, when the name ends at one.</param>
/// <param name="Declarations">Where each member of the name is declared, in the order they are written.</param>
/// <param name="Owner">The entity that declares the reference.</param>
/// <param name="Path">The members of the key that the name goes into after the reference.</param>
internal sealed record HeldColumns(
    IReadOnlyList<NavigationHop> Hops,
    ReferenceModel Reference,
    CatalogEntity Entity,
    IReadOnlyList<ReferenceColumn> Columns,
    PropertyModel? Member,
    IReadOnlyList<LocationInfo?> Declarations,
    CatalogEntity Owner,
    IReadOnlyList<string> Path
)
{
    /// <summary>The C# key type of the referenced entity when <see cref="IsReference"/> is true (086).</summary>
    public EntityKeyType? KeyType { get; init; }

    /// <summary>Whether the path ends in a reference, or at a key, and not in a value member.</summary>
    public bool IsReference => Member is null;
}

/// <summary>What a unit declares, for the expressions written in it.</summary>
/// <param name="Name">The unit, as diagnostics name it.</param>
/// <param name="Alias">The alias of the row.</param>
/// <param name="Root">The entity of the row.</param>
/// <param name="Parameters">The declared parameters.</param>
/// <param name="Entities">The entities of every module.</param>
/// <param name="Convention">The naming convention.</param>
/// <param name="Module">The module of the unit, whose session values it reads and whose functions a name alone calls.</param>
/// <param name="Called">Where what the functions that the unit calls say of it is gathered.</param>
internal sealed record UnitContext(
    string Name,
    string Alias,
    CatalogEntity Root,
    EquatableArray<QueryParameter> Parameters,
    EntityCatalog Entities,
    NamingConvention Convention,
    string Module,
    CalledFunctions Called
)
{
    /// <summary>Whether it is the query of a <c>view</c>, which another query may be merged with (107).</summary>
    public bool IsOfAView { get; init; }

    /// <summary>What a function is found to be, where the unit is the body of one that is judged (106); else null.</summary>
    public System.Func<FunctionInModule, FunctionJudgement>? JudgedSoFar { get; init; }

    /// <summary>The <c>with</c> bindings in scope; null when the result is not a single value.</summary>
    public IReadOnlyDictionary<string, BindingValue?> Bindings { get; init; } =
        new Dictionary<string, BindingValue?>();

    /// <summary>Where each binding in scope is declared, when <see cref="Names"/> is told.</summary>
    public IReadOnlyDictionary<string, LocationInfo>? BindingLocations { get; init; }

    /// <summary>Where the alias of the row is declared.</summary>
    public LocationInfo? AliasLocation { get; init; }

    /// <summary>What is told of the names that are resolved, if anything is.</summary>
    public NameIndex? Names { get; init; }

    /// <summary>Whether the statement reads its row under the alias, as a statement with joins does.</summary>
    public bool QualifiesRoot { get; init; }

    /// <summary>The list whose items an insert writes a row for (055).</summary>
    public RowsFromList? Rows { get; init; }

    /// <summary>Whether the unit reads the members of a record, as a mutation does (055).</summary>
    public bool TakesRecords { get; init; }

    /// <summary>Whether there is a row whose members can be read; an insert has none.</summary>
    public bool ReadsRow { get; init; } = true;

    /// <summary>Whether the query has no main <c>from</c> clause (042, 056).</summary>
    public bool WithoutFrom { get; init; }

    /// <summary>Whether a name is that of a member or of a reference of the row.</summary>
    public bool HasMember(string name) => Root.HasMember(name);

    /// <summary>Whether the parameter of that name is declared <c>name: Type?</c> (052).</summary>
    public bool MayBeMissing(string name) => Parameters.Any(x => x.Name == name && x.MayBeMissing);

    /// <summary>Whether the parameter of that name is declared <c>name: Type? = null</c> (100).</summary>
    public bool IsNullByDefault(string name) =>
        Parameters.Any(x => x.Name == name && x.IsNullWhenLeftOut);

    /// <summary>What a statement binds of a parameter, or of one part of the key that it holds.</summary>
    /// <param name="name">The parameter.</param>
    /// <param name="readsValue">Whether it is read as the value of a nullable value type, which is there.</param>
    /// <param name="part">The part of the key; null for a value.</param>
    /// <param name="isGuarded">Whether a <c>when</c> has made sure that it is there.</param>
    public ParameterInput InputOfParameter(
        string name,
        bool readsValue,
        ReferenceKeyPart? part = null,
        bool isGuarded = false
    )
    {
        var mayBeMissing = MayBeMissing(name) && !isGuarded;
        var converted = part is null ? ConvertedParameter(name) : part.ConvertedWhere(mayBeMissing);

        return new ParameterInput(name, readsValue, converted, part)
        {
            MayBeMissing = mayBeMissing,
        };
    }

    /// <summary>What a statement binds of a <c>with</c> binding, or of one part of the key that it holds.</summary>
    /// <param name="name">The binding.</param>
    /// <param name="part">The part of the key; null for a value.</param>
    public BindingInput InputOfBinding(string name, ReferenceKeyPart? part = null) =>
        new(
            name,
            part is null ? ConvertedBinding(name) : part.ConvertedWhere(IsOptionalBinding(name)),
            part
        )
        {
            MayBeMissing = part is not null && IsOptionalBinding(name),
        };

    private bool IsOptionalBinding(string name) =>
        Bindings.TryGetValue(name, out var binding) && binding is { IsNullable: true };

    // One of a type that there is not, which has its own error, is not among the parameters.
    private ConvertedValue? ConvertedParameter(string name) =>
        Parameters.FirstOrDefault(x => x.Name == name) is { } declared
            ? ConvertedValue.Of(declared.CSharp, declared.MayBeMissing && !declared.IsList)
            : null;

    // The statement of a binding returns its row or fails, so what it holds is null only where the member may be.
    private ConvertedValue? ConvertedBinding(string name) =>
        Bindings.TryGetValue(name, out var binding) && binding is { } held
            ? ConvertedValue.Of(held.CSharp, held.IsNullable)
            : null;
}
