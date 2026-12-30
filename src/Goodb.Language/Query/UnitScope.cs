using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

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

    // The number of the parameter of each value. Uses of the same value share it, so that equal expressions are the
    // same SQL: a database takes a key of a distinct result only when it is written as what is selected.
    private readonly Dictionary<(SqlInput Input, GoodbType Type, bool IsList), int> _numbers = [];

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
        Diagnostics.Any(x =>
            x.Location == written && x.Descriptor == DiagnosticDescriptors.InvalidOperand
        );

    /// <summary>The <c>when</c> parameters of the clause being translated.</summary>
    public IReadOnlyList<string> Guards { get; set; } = [];

    public List<SqlJoin> Joins { get; set; } = [];

    /// <summary>Whether columns of the row are written with its alias.</summary>
    public bool QualifiesRoot { get; set; } = unit.QualifiesRoot;

    /// <summary>Whether there is a row whose members can be read, as the update of an upsert has one.</summary>
    public bool ReadsRow { get; set; } = unit.ReadsRow;

    /// <summary>What translates the queries in parentheses and the methods of collections; a mutation has none.</summary>
    public CollectionPlanner? Collections { get; set; }

    /// <summary>What translates aggregate functions over collections and inline queries; a mutation has none.</summary>
    public AggregatePlanner? Aggregates { get; set; }

    protected override bool ReadsCollections => Collections is not null;

    public override string? JsonReadRefusal => unit.Entities.HasNoSession ? "a migration" : null;

    /// <summary>The number of values bound so far.</summary>
    public int BindCount => _binds.Count;

    /// <summary>The names of the rows that can be read here.</summary>
    public IEnumerable<RowSymbol> Rows => _names.Rows.Values;

    /// <summary>The aliases of the rows around, which a source here must not take.</summary>
    public IEnumerable<string> Aliases => _takenAliases;

    protected override string Subject => unit.Name;

    /// <summary>Forgets the values bound after the first <paramref name="count"/>.</summary>
    public void Forget(int count)
    {
        _binds.RemoveRange(count, _binds.Count - count);
        _items.RemoveAll(x => x.Binds > count);

        foreach (var forgotten in _numbers.Where(x => x.Value > count).ToList())
        {
            _numbers.Remove(forgotten.Key);
        }
    }

    /// <summary>Remembers what is in scope, for <see cref="Leave"/>.</summary>
    public (VisibleNames Names, HashSet<string> TakenAliases) Enter()
    {
        var outer = (_names, _takenAliases);
        _takenAliases = new(_takenAliases);

        return outer;
    }

    public void Leave((VisibleNames Names, HashSet<string> TakenAliases) outer) =>
        (_names, _takenAliases) = outer;

    /// <summary>The names in scope as they are now, which later declarations do not change.</summary>
    public VisibleNames Capture() => _names;

    /// <summary>Makes captured names the visible ones, which <see cref="Leave"/> ends. The aliases taken stay so.</summary>
    public void Use(VisibleNames names) => _names = names;

    public void Declare(RowSymbol row)
    {
        // The entity of a row of a collection is known only here; a parser says that of a row of an entity.
        unit.Names?.Describe(row.Declaration, row.Entity.Model.Name);

        _names = _names.With(row);
        _takenAliases.Add(row.SqlAlias);
    }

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
            { Value: { } value } => value.Type.Name + (value.CanBeNull ? "?" : string.Empty),
            { Collection: not null } => "a collection",
            _ => null,
        };

    public RowSymbol? Row(string name) => _names.Rows.TryGetValue(name, out var row) ? row : null;

    public LetSymbol? Let(string name) => _names.Lets.TryGetValue(name, out var let) ? let : null;

    /// <summary>Whether an expression reads a member of a row, itself or through a <c>let</c>.</summary>
    public bool ReadsAnyRow(Expression expression) =>
        expression
            .DescendantsAndSelf()
            .Any(x =>
                x switch
                {
                    NameExpression name => NamesRow(name),
                    // The collection of 'x in name' is not a node of its own, and a 'let' can name one of a row.
                    MembershipExpression { Parameter: { } list } => LetReadsRow(list.Name),
                    _ => false,
                }
            );

    private bool NamesRow(NameExpression name) =>
        _names.Rows.TryGetValue(name.Segments[0].Text, out var row)
            ? name.Segments.Count > 1 || row.IsOptional
            : LetReadsRow(name.Segments[0].Text);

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
                ? ColumnsAlong(row, x.Segments) is { IsOneValue: false }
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
        if (unit.Entities.SessionValue(unit.Module, value.Name) is not { } access)
        {
            Report(
                DiagnosticDescriptors.UnknownSessionValue,
                value.Location,
                value.Name,
                unit.Module
            );

            return null;
        }

        if (unit.Entities.HasNoSession)
        {
            Report(
                DiagnosticDescriptors.SessionValueNotAllowed,
                value.Location,
                $"a migration has no session, so it has no value of '{SessionExpression.Prefix}{value.Name}'"
            );

            return null;
        }

        return Bind(access.Input, GoodbType.From(access.Declared.DslType));
    }

    /// <summary>
    /// The session value that a member of an entity of <paramref name="module"/> takes by default, held to the
    /// <paramref name="limit"/> of its column (079). Null without a declaration of the value, which is said of the schema,
    /// and the unit is then left out.
    /// </summary>
    public ParamValue? SessionDefault(string module, string name, DecimalLimit? limit)
    {
        if (unit.Entities.SessionValue(module, name) is not { } access)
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

        if (Row(first.Text) is not { } row)
        {
            ReportNoRow(first);

            return null;
        }

        Say(first, row);

        if (!CheckConditionalAccess(name.Segments, row))
        {
            return null;
        }

        if (ColumnsAlong(row, name.Segments) is { } held)
        {
            SayMembers(name.Segments, held.Declarations);

            return Read(held, row);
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
        var alias = JoinPath.Add(path.Hops, row, Joins, unit.Convention);

        return new Operand(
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
    }

    // Only a value that the caller or a binding gives is compared with a reference, and only one of the base of the key:
    // two rows compare the members that they mean.
    public override bool IsComparedReference(Expression side, Expression other) =>
        side.Unwrapped is NameExpression { Segments.Count: > 1 } name
        && Row(name.Segments[0].Text) is { } row
        && ColumnsAlong(row, name.Segments, takesKeyOfOne: true)
            is { IsReference: true, IsOneValue: true } held
        && IsGivenValueOf(other.Unwrapped, held.Columns[0].DslType);

    public override Operand? ComparedReference(Expression side)
    {
        var name = (NameExpression)side.Unwrapped;
        var row = Row(name.Segments[0].Text)!;
        Say(name.Segments[0], row);

        if (!CheckConditionalAccess(name.Segments, row))
        {
            return null;
        }

        var held = ColumnsAlong(row, name.Segments, takesKeyOfOne: true)!;
        SayMembers(name.Segments, held.Declarations);

        return Read(held, row);
    }

    public override bool ReportsPrimaryKeyForOtherKey(Expression left, Expression right) =>
        ReportsPrimaryKeyComparedWith(left, right) || ReportsPrimaryKeyComparedWith(right, left);

    // A binding that holds a primary key is not what a reference by another key is compared with (086).
    private bool ReportsPrimaryKeyComparedWith(Expression side, Expression other)
    {
        if (
            side.Unwrapped is not NameExpression { Segments.Count: > 1 } name
            || Row(name.Segments[0].Text) is not { } row
            || ColumnsAlong(row, name.Segments, takesKeyOfOne: true)
                is not { IsReference: true } held
        )
        {
            return false;
        }

        var (owner, reference) = LastReferenceOf(held);

        foreach (var given in ReferredKey.NamesGiven(other))
        {
            if (
                unit.Bindings.TryGetValue(given.Path, out var binding)
                && binding is not null
                && ReferredKey.PrimaryKeyRefusal(
                    owner,
                    reference,
                    given.Path,
                    binding.KeyOf,
                    binding.Alias,
                    unit.Entities,
                    unit.Convention,
                    name.Path
                )
                    is { } refusal
            )
            {
                Invalid(given.Location, refusal);

                return true;
            }
        }

        return false;
    }

    private bool IsGivenValueOf(Expression expression, string dslType) =>
        expression switch
        {
            ParameterExpression x => unit.Parameters.Any(p =>
                p.Name == x.Name && !p.IsList && p.DslType == dslType
            ),
            NameExpression { Segments.Count: 1 } x => unit.Bindings.TryGetValue(
                x.Segments[0].Text,
                out var binding
            )
                && binding is { Entity: null }
                && binding.Type == GoodbType.From(dslType),
            _ => false,
        };

    /// <summary>Says that <paramref name="segment"/> is the name of that row.</summary>
    public void Say(NameSegment segment, RowSymbol row)
    {
        // The row of an item, or of a value that an entity holds, has no name that is written.
        if (segment.Text[0] == ReadValuesQuery.Hidden)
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

    // What a name reads from the columns of a reference, which the row that refers holds itself: all of a composite key
    // (040), those of a part that is a reference, or one member of the key. Null for any other name, which is read
    // from the joined row. With 'takesKeyOfOne', a name that ends in a reference to a key of one column reads that
    // column (045).
    private HeldColumns? ColumnsAlong(
        RowSymbol row,
        EquatableArray<NameSegment> segments,
        bool takesKeyOfOne = false
    )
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

            // A reference to a key of one column is that column only where a value of the key is compared with it (045).
            if (columns.Count > 1 || takesKeyOfOne || rest.Count > 0)
            {
                var under = columns
                    .Where(x =>
                        x.Path.Count >= rest.Count && x.Path.Take(rest.Count).SequenceEqual(rest)
                    )
                    .ToList();

                if (under.Count > 0 && HoldsWhole(target, rest, under))
                {
                    return Held(hops, owner, reference, target, rest, under, takesKeyOfOne);
                }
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
        List<ReferenceColumn> columns,
        bool takesKeyOfOne
    )
    {
        if (PartAt(target, path, declarations: []) is not { } part)
        {
            return null;
        }

        // A part that refers to an entity with a key of one member is no key of several: only a value of that key is
        // compared with it as a whole.
        if (!takesKeyOfOne && path.Count > 0 && part.Member is null && !part.Entity.HasCompositeKey)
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
        );
    }

    // Follows the path into the key of an entity, to the value or the entity at its end.
    private KeyPart? PartAt(
        CatalogEntity entity,
        IEnumerable<string> path,
        IReadOnlyList<LocationInfo?> declarations
    )
    {
        if (path.FirstOrDefault() is not { } name)
        {
            return new KeyPart(entity, Member: null, declarations);
        }

        if (entity.Model.Properties.FirstOrDefault(x => x.Name == name) is { } property)
        {
            return new KeyPart(entity, property, [.. declarations, property.DeclaredAt]);
        }

        return
            entity.Model.References.FirstOrDefault(x => x.Name == name) is { } reference
            && unit.Entities.Target(entity, reference) is { } target
            ? PartAt(target, path.Skip(1), [.. declarations, reference.DeclaredAt])
            : null;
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

    private Operand Read(HeldColumns held, RowSymbol row)
    {
        var alias =
            held.Hops.Count == 0
                ? row.SqlAlias
                : JoinPath.Add(held.Hops, row, Joins, unit.Convention);

        var qualifier = QualifiesRoot || !row.IsRoot || held.Hops.Count > 0 ? alias : null;

        var mayBeAbsent =
            row.IsOptional
            || !held.Reference.IsRequired
            || held.Hops.Any(x => !x.Reference.IsRequired);

        // A shared column holds a value whether the reference is there or not, which the guard columns say.
        var guards =
            !held.Reference.IsRequired && held.Columns.Any(x => x.IsShared)
                ? GuardColumnsOf(held, qualifier)
                : new EquatableArray<SqlExpr>([]);

        var parts = held
            .Columns.Select(x =>
            {
                var column = (SqlExpr)
                    unit.Entities.ColumnOf(
                        held.Owner,
                        x.Column,
                        x.Stored,
                        qualifier,
                        unit.Convention
                    );

                return new Operand(
                    x.IsShared && guards.Count > 0 ? new GuardedExpr(guards, column) : column,
                    x.Stored.Value,
                    held.Member
                )
                {
                    Absence = Absence.If(mayBeAbsent),
                };
            })
            .ToList();

        return held.IsOneValue
            ? parts[0]
            : new Operand(parts[0].Sql, GoodbType.From(held.Entity.Model.Name))
            {
                Absence = Absence.If(mayBeAbsent),
                Key = new CompositeValue(
                    held.Entity,
                    parts,
                    [.. held.Columns.Select(x => ReferredColumn(held, x))]
                )
                {
                    OtherKeyPart = OtherKeyPartOf(held),
                },
            };
    }

    // The column, in the table of the entity that is compared, that one of these holds: what two keys pair their parts by,
    // however each of them is reached.
    private string ReferredColumn(HeldColumns held, ReferenceColumn column)
    {
        var entity = unit.Entities.Target(held.Owner, held.Reference)!;
        var referred = column.Referenced;

        foreach (var name in held.Path)
        {
            var reference = entity.Model.References.First(x => x.Name == name);

            referred = unit
                .Entities.ColumnsOf(entity, reference, unit.Convention)
                .First(x => x.Column == referred)
                .Referenced;

            entity = unit.Entities.Target(entity, reference)!;
        }

        return referred;
    }

    // The member that a reference by another key refers by, or null for one that holds the primary key.
    private string? OtherKeyPartOf(HeldColumns held)
    {
        if (!held.IsReference)
        {
            return null;
        }

        var (owner, reference) = LastReferenceOf(held);

        if (
            unit.Entities.Target(owner, reference) is not { } target
            || ReferredKey.IsPrimary(
                reference,
                target,
                unit.Entities.ColumnsOf(owner, reference, unit.Convention),
                unit.Entities,
                unit.Convention
            )
        )
        {
            return null;
        }

        return (reference.KeyParts.FirstOrDefault(x => !x.IsShared) ?? reference.KeyParts[0]).Part;
    }

    // The reference that a name ends at, and the entity that declares it: the path goes on into the key it holds.
    private (CatalogEntity Owner, ReferenceModel Reference) LastReferenceOf(HeldColumns held)
    {
        var (owner, reference) = (held.Owner, held.Reference);

        foreach (var name in held.Path)
        {
            owner = unit.Entities.Target(owner, reference)!;
            reference = owner.Model.References.First(x => x.Name == name);
        }

        return (owner, reference);
    }

    private EquatableArray<SqlExpr> GuardColumnsOf(HeldColumns held, string? qualifier) =>
        new([
            .. unit
                .Entities.ColumnsOf(held.Owner, held.Reference, unit.Convention)
                .GuardColumns()
                .Select(x => (SqlExpr)new ColumnExpr(qualifier, x.Column, x.Stored)),
        ]);

    // The parts of a key that a parameter or a binding holds, each bound by itself. None for a key without a column,
    // which names no member of the entity: the schema has that error.
    private Operand? Held(CatalogEntity entity, System.Func<ReferenceKeyPart, SqlInput> input)
    {
        var columns = unit.Entities.KeyOf(entity, unit.Convention).Columns;

        if (columns.Count == 0)
        {
            return null;
        }

        var parts = columns.Select(x => PartOf(x, input)).ToList();

        return new Operand(parts[0].Sql, GoodbType.From(entity.Model.Name))
        {
            Key = new CompositeValue(entity, parts, [.. columns.Select(x => x.Column)]),
        };
    }

    private Operand PartOf(KeyColumn column, System.Func<ReferenceKeyPart, SqlInput> input) =>
        Bind(
            input(new ReferenceKeyPart(column.Property) { CSharp = column.CSharp }),
            GoodbType.From(column.DslType)
        );

    private void ReportNoRow(NameSegment first)
    {
        if (_names.Lets.ContainsKey(first.Text))
        {
            Invalid(first.Location, $"'{first.Text}' is a value, which has no members");

            return;
        }

        Report(DiagnosticDescriptors.UndeclaredAlias, first.Location, first.Text, string.Empty);
    }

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
                reference is { IsRequired: true, Kind: ReferenceKind.Ref }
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
        unit.Entities.Functions.Find(call.Library ?? unit.Module, call.Name) is { } function
            ? GoodbType.From(function.ResultType)
            : null;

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

        return property is null ? null : GoodbType.From(property.DslType);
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
        if (key.Unwrapped is ParameterExpression parameter && MayBeMissing(parameter))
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
                    is { IsList: false, IsOptional: false } declared
                    && declared.DslType == type.Name => unit.InputOfParameter(
                x.Name,
                readsValue: false
            ),
            LiteralExpression x when WrittenKey.IsOf(x, type) => ConstantInput.Written(
                x.Text,
                type
            ),
            _ => null,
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
                $"'{path[path.Count - 1].Text}' is a key of several columns, and one value is expected here; name one of its parts"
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
            Report(
                DiagnosticDescriptors.AggregateNotAllowedHere,
                call.Location,
                call.Name,
                "a 'mutation'"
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

    public override bool EndsInLength(NameExpression name)
    {
        var segments = name.Segments;

        if (segments.Count < 2 || segments[segments.Count - 1].Text != "Length")
        {
            return false;
        }

        // 'alias.Length' is a member of the row or nothing; after a binding, it is the length of its text, and after a
        // record that of the text of a member.
        var isLength =
            Row(segments[0].Text) is null && RecordNamed(segments[0].Text) is not null
                ? segments.Count == 3
            : Row(segments[0].Text) is not { } row
                ? segments.Count == 2
                    && (
                        unit.Bindings.ContainsKey(segments[0].Text)
                        || _names.Lets.ContainsKey(segments[0].Text)
                    )
            : segments.Count > 2
                && NavigationPath.Resolve(
                    row.Entity,
                    [.. segments.Skip(1).Select(x => x.Text)],
                    unit.Entities,
                    unit.Convention,
                    out _
                )
                    is null;

        if (isLength)
        {
            var last = segments[segments.Count - 1];
            unit.Names?.Add(last.Location, last.Text, NameKind.BuiltinMember);
        }

        return isLength;
    }

    /// <summary>Whether an expression reads a member of another entity through a reference of the row.</summary>
    public bool Navigates(Expression expression) =>
        expression
            .DescendantsAndSelf()
            .OfType<NameExpression>()
            .Any(x =>
                x.Segments.Count > 2
                && unit.Root.Model.References.Any(r => r.Name == x.Segments[1].Text)
                // The columns of a composite reference are read from the row itself, and so is the foreign key that a
                // part of it is compared by (045); written anywhere else, such a part is refused.
                && !(
                    Row(x.Segments[0].Text) is { IsRoot: true } row
                    && ColumnsAlong(row, x.Segments, takesKeyOfOne: true) is { Hops.Count: 0 }
                )
            );

    public override Operand? DatabaseCall(
        FunctionExpression call,
        PredicateTranslator translator
    ) =>
        new DatabaseCallTranslator(
            this,
            translator,
            new CallSite(unit.Name, unit.Module, unit.Entities.Functions, unit.Called)
        ).Translate(call);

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
            var declared => Bound(declared),
        };

    // A key that is there has all its parts, so the first of them says it alone.
    public override Operand? Presence(ParameterExpression parameter)
    {
        if (Declared(parameter) is not { EntityTypeLocation: not null } declared)
        {
            return Parameter(parameter);
        }

        var columns = unit.Entities.KeyOf(KeyEntityOf(declared.Name)!, unit.Convention).Columns;

        return columns.Count > 0 ? PartOf(columns[0], PartInput(declared)) : null;
    }

    private System.Func<ReferenceKeyPart, SqlInput> PartInput(QueryParameter declared) =>
        part => unit.InputOfParameter(declared.Name, readsValue: declared.IsOptional, part);

    // The name was found when the parameters of the unit were typed.
    private Operand? KeyOf(QueryParameter declared) =>
        Held(KeyEntityOf(declared.Name)!, PartInput(declared)) is { } held
            ? held with
            {
                Input = declared.Name,
                Absence = AbsenceOf(declared),
            }
            : null;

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
        if (_names.Rows.ContainsKey(name))
        {
            Invalid(location, $"'{name}' is a row; compare one of its members");
        }
        else if (ReadsRow && unit.HasMember(name))
        {
            Report(DiagnosticDescriptors.UnqualifiedMember, location, name, unit.Alias);
        }
        else
        {
            var suggestion = ClosestName.To(name, NamesInScope()) is { } closest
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

    private Operand Bound(QueryParameter declared)
    {
        // An optional value type is only read under its 'when', where it has a value.
        var type = GoodbType.From(declared.DslType);
        var isNullableValue = declared.IsOptional && !declared.IsList && !type.IsHeldByReference;

        return Bind(
            unit.InputOfParameter(declared.Name, readsValue: isNullableValue),
            type,
            declared.IsList
        ) with
        {
            Input = declared.Name,
            Absence = AbsenceOf(declared),
        };
    }

    private static Absence AbsenceOf(QueryParameter declared) =>
        declared.MayBeMissing ? Absence.Of(declared.Name) : Absence.None;

    public override bool MayBeMissing(ParameterExpression parameter) =>
        unit.MayBeMissing(parameter.Name);

    public override bool RefusesMissing(Operand operand, LocationInfo location)
    {
        if (operand.Absence.Parameter is not { } name)
        {
            return false;
        }

        ReportMissing(name, location);

        return true;
    }

    private void ReportMissing(string name, LocationInfo location) =>
        Invalid(
            location,
            $"'{name}' may be missing, and a missing value is neither compared nor searched for; give it one with "
                + $"'??', or, for a filter of a query, declare it 'optional' and write 'when {name}'"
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
    ) =>
        Diagnostics.Add(
            ValueComparison.Unsupported(unit.Name, location, member?.Name, type, comparison)
        );

    private Operand? Bare(NameSegment segment)
    {
        if (Let(segment.Text) is { } let)
        {
            unit.Names?.Add(segment.Location, segment.Text, NameKind.Let, let.Declaration);

            if (let.Value is null && let.Collection is not null)
            {
                Report(
                    DiagnosticDescriptors.InvalidCollectionUse,
                    segment.Location,
                    $"'{segment.Text}' is a collection; select it as a member, or aggregate it"
                );
            }

            return let.Value;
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
                return Held(keyed, part => unit.InputOfBinding(segment.Text, part)) is { } parts
                    ? parts with
                    {
                        Input = segment.Text,
                    }
                    : null;
            }

            if (binding is { } held)
            {
                return Bind(unit.InputOfBinding(segment.Text), held.Type) with
                {
                    Input = segment.Text,
                    Absence = Absence.If(held.IsNullable),
                };
            }

            Invalid(segment.Location, $"the result of '{segment.Text}' is not a single value");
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
/// <param name="Value">What it holds, or null for a collection and for a value that is wrong.</param>
/// <param name="Collection">What a collection is, to be read wherever it is used.</param>
/// <param name="ReadsRow">Whether it depends on a row.</param>
internal sealed record LetSymbol(Operand? Value, Expression? Collection, bool ReadsRow)
{
    /// <summary>Where the name is declared.</summary>
    public LocationInfo? Declaration { get; init; }

    /// <summary>The names a collection was named among, which it is read with.</summary>
    public VisibleNames? Among { get; init; }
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
}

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
    /// <summary>Whether it is one value, and no key of several columns.</summary>
    public bool IsOneValue => Columns.Count == 1;

    /// <summary>Whether the path ends in a reference, or at a key, and not in a value member.</summary>
    public bool IsReference => Member is null;
}

/// <summary>Where a path into the key of an entity ends.</summary>
/// <param name="Entity">The entity that declares the value, or whose key it is.</param>
/// <param name="Member">The value member, when the path ends at one.</param>
/// <param name="Declarations">Where each member of the path is declared.</param>
internal sealed record KeyPart(
    CatalogEntity Entity,
    PropertyModel? Member,
    IReadOnlyList<LocationInfo?> Declarations
);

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

    /// <summary>What a statement binds of a parameter, or of one part of the key that it holds.</summary>
    /// <param name="name">The parameter.</param>
    /// <param name="readsValue">Whether it is optional and its clause has made sure that it holds a value.</param>
    /// <param name="part">The part of the key; null for a value.</param>
    public ParameterInput InputOfParameter(
        string name,
        bool readsValue,
        ReferenceKeyPart? part = null
    )
    {
        var mayBeMissing = MayBeMissing(name);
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
        new(name, part is null ? ConvertedBinding(name) : part.Converted, part);

    // One of a type that there is not, which has its own error, is not among the parameters.
    private ConvertedValue? ConvertedParameter(string name) =>
        Parameters.FirstOrDefault(x => x.Name == name) is { } declared
            ? ConvertedValue.Of(
                declared.CSharp,
                (declared.IsOptional || declared.MayBeMissing) && !declared.IsList
            )
            : null;

    // The statement of a binding returns its row or fails, so what it holds is null only where the member may be.
    private ConvertedValue? ConvertedBinding(string name) =>
        Bindings.TryGetValue(name, out var binding) && binding is { } held
            ? ConvertedValue.Of(held.CSharp, held.IsNullable)
            : null;
}
