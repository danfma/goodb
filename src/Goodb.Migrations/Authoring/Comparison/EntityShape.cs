using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>
/// An entity as the database that it is, in the words of the schema: what two entities have to agree on to need no
/// statement. It is taken from the lowering of the generator, so that what the lowering makes one is one here, and it
/// says nothing of the order of the columns.
/// </summary>
/// <param name="Module">The module of the entity.</param>
/// <param name="Model">The declaration that the shape was taken from, which a statement is written from.</param>
/// <param name="Table">The table on PostgreSQL, with its schema.</param>
/// <param name="SqliteTable">The name of the table on SQLite; null for a schema that does not run there (077).</param>
/// <param name="Members">The members that have a column.</param>
/// <param name="Constraints">Every constraint that the table is created with, its key included.</param>
/// <param name="Targets">What the columns of its references were read from.</param>
internal sealed record EntityShape(
    string Module,
    EntityModel Model,
    TableRef Table,
    string? SqliteTable,
    IReadOnlyList<MemberShape> Members,
    IReadOnlyList<ComparedConstraint> Constraints,
    ReferenceTargets Targets
)
{
    /// <summary>The tables of its collections that have one (048).</summary>
    public IReadOnlyList<TableRef> CollectionTables { get; init; } = [];

    /// <summary>The foreign keys that its table is created with.</summary>
    public IReadOnlyList<ForeignKeyDef> ForeignKeys { get; init; } = [];

    /// <summary>Those of each of <see cref="CollectionTables"/>, in the same order.</summary>
    public IReadOnlyList<IReadOnlyList<ForeignKeyDef>> CollectionForeignKeys { get; init; } = [];

    /// <summary>Its table and those of its collections.</summary>
    public IEnumerable<TableRef> Tables => CollectionTables.Prepend(Table);

    /// <summary>Every index that the table is created with (063).</summary>
    public IReadOnlyList<ComparedIndex> Indexes { get; init; } = [];

    public string Name => Model.Name;

    public QualifiedEntityName QualifiedName => QualifiedEntityName.From(Module, Name);

    private ComparedConstraint? PrimaryKey =>
        Constraints.FirstOrDefault(x => x.Role == ConstraintRole.PrimaryKey);

    /// <summary>The members of the primary key, in its order; none without a key.</summary>
    public IReadOnlyList<string> Key => PrimaryKey?.Members ?? [];

    // Two parts of one reference are one member and a composite key.
    private bool HasKeyOfOneName => Key.Count == 1 && !EntityColumns.HasCompositeKey(Model);

    /// <summary>The type of the key when it is of one member, which a reference of one column takes; else null.</summary>
    public string? SingleKeyType => HasKeyOfOneName ? Member(Key[0])!.Type : null;

    /// <summary>The column type of that key; null for that of its type, or without such a key.</summary>
    public DatabaseColumnType? SingleKeyColumnType =>
        HasKeyOfOneName ? Member(Key[0])!.ColumnType : null;

    /// <summary>The size of that key; null for none, or without such a key.</summary>
    public TypeSize? SingleKeySize => HasKeyOfOneName ? Member(Key[0])!.Size : null;

    /// <summary>The value type, column type, and size of each single-own-column reference member (086).</summary>
    public IReadOnlyDictionary<string, ReferenceOwnColumn> OwnColumns { get; init; } =
        new Dictionary<string, ReferenceOwnColumn>(System.StringComparer.Ordinal);

    /// <summary>The columns that each member has, and each part of a reference under its <see cref="PartName"/>.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ColumnsByName { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(System.StringComparer.Ordinal);

    /// <summary>The constraints that are not over one member alone: those of several members, and the checks of the entity.</summary>
    public IEnumerable<ComparedConstraint> ConstraintsOfTheEntity =>
        Constraints.Where(x => x.OwnerMember is null);

    /// <summary>The databases that the schema runs on (077).</summary>
    public TargetDatabase Database { get; init; }

    /// <summary>Whether both have a primary key of the same members, and of the same columns of them.</summary>
    public bool HasKeyOf(EntityShape other) =>
        Key.SequenceEqual(other.Key)
        && (PrimaryKey?.PartLayout ?? new([])).Equals(other.PrimaryKey?.PartLayout ?? new([]));

    /// <summary>The same entity, whose statements write each call of the language (105) as <paramref name="calls"/> tells it.</summary>
    public EntityShape With(LanguageCalls calls) =>
        this with
        {
            Model = Model with
            {
                Properties = new EquatableArray<PropertyModel>([
                    .. Model.Properties.Select(calls.Of),
                ]),
                Indexes = new EquatableArray<IndexModel>([.. Model.Indexes.Select(calls.Of)]),
                Constraints = calls.Of(Model.Constraints),
            },
            Constraints =
            [
                .. Constraints.Select(x =>
                    x.Declaration is { } declaration
                        ? x with
                        {
                            Declaration = calls.Of(declaration),
                        }
                        : x
                ),
            ],
            Indexes = [.. Indexes.Select(x => x with { Declaration = calls.Of(x.Declaration) })],
        };

    /// <summary>
    /// The same entity without those members, and without what names one of them: what a table is once their columns are
    /// dropped.
    /// </summary>
    public EntityShape Without(IReadOnlyCollection<string> members)
    {
        if (members.Count == 0)
        {
            return this;
        }

        return this with
        {
            Model = Model with
            {
                Properties = new EquatableArray<PropertyModel>([
                    .. Model.Properties.Where(x => !members.Contains(x.Name)),
                ]),
                Constraints = new EquatableArray<ConstraintModel>([
                    .. Model.Constraints.Where(x =>
                        !x.Targets.Select(PartName.MemberOf).Any(members.Contains)
                    ),
                ]),
                Indexes = new EquatableArray<IndexModel>([.. Model.Indexes.Where(Stays)]),
            },
            Members = [.. Members.Where(x => !members.Contains(x.Name))],
            Constraints = [.. Constraints.Where(x => !x.NamedMembers.Any(members.Contains))],
            Indexes =
            [
                .. Indexes
                    .Select(x => (Index: x, Declarations: x.Declarations.Where(Stays).ToList()))
                    .Where(x => x.Declarations.Count > 0)
                    .Select(x =>
                        x.Index with
                        {
                            Declaration = x.Declarations[0],
                            Repeats = [.. x.Declarations.Skip(1)],
                        }
                    ),
            ],
        };

        bool Stays(IndexModel index) => !index.NamedMembers.Any(members.Contains);
    }

    /// <summary>Whether the database computes the member (116) from one that <paramref name="isAskedAbout"/> takes.</summary>
    public bool IsComputedFrom(MemberShape member, System.Func<string, bool> isAskedAbout) =>
        member.IsComputed
        && Model
            .Properties.First(x => x.Name == member.Name)
            .Kept!.NamesRead.Any(x => isAskedAbout(PartName.MemberOf(x)));

    public MemberShape? Member(string name) => Members.FirstOrDefault(x => x.Name == name);

    /// <summary>The single own column of <paramref name="member"/> when it is a single-column reference; else null.</summary>
    public ReferenceOwnColumn? SingleOwnColumnOf(MemberShape member) =>
        OwnColumns.TryGetValue(member.Name, out var own) ? own : null;

    /// <summary>The entity that a reference of this one goes to, of this module or of another (049).</summary>
    public QualifiedEntityName TargetOf(MemberShape reference) =>
        QualifiedEntityName.Meant(Module, reference.Type);

    /// <summary>
    /// Whether two lists of names are the same columns here. A name that is of nothing here is the same as none: what
    /// was declared with it cannot stay, though its columns may (040, 096).
    /// </summary>
    public bool HasOneMeaningFor(IEnumerable<string> names, IEnumerable<string> others) =>
        ColumnsOf(names) is { } columns
        && ColumnsOf(others) is { } same
        && columns.SequenceEqual(same);

    /// <summary>Whether each of those parts is one that a reference has here (096).</summary>
    public bool HasParts(IEnumerable<string> names) => names.All(x => Held(x) is not null);

    // Null when one of them is of nothing here.
    private List<string>? ColumnsOf(IEnumerable<string> names)
    {
        var held = names.Select(Held).ToList();

        return held.Contains(null)
            ? null
            : [.. held.OfType<string>().SelectMany(x => ColumnsByName[x]).Distinct()];
    }

    // The name that the columns are known by: an expression reads 'day.month' of the member 'day' (106), which is no part
    // of a reference.
    private string? Held(string name)
    {
        if (ColumnsByName.ContainsKey(name))
        {
            return name;
        }

        var member = PartName.MemberOf(name);

        return Members.Any(x => x.Name == member && !x.IsReference) ? member : null;
    }

    public bool RefersTo(QualifiedEntityName entity) =>
        Members.Any(x => x.IsReference && TargetOf(x) == entity);

    /// <summary>The entities that the references go to, of the members that <paramref name="isAskedAbout"/> takes.</summary>
    public IEnumerable<QualifiedEntityName> TargetsOf(System.Func<string, bool> isAskedAbout) =>
        Members.Where(x => x.IsReference && isAskedAbout(x.Name)).Select(TargetOf);

    /// <summary>The constraints over the columns of that member and no other.</summary>
    public IEnumerable<ComparedConstraint> ConstraintsOf(string member) =>
        Constraints.Where(x => x.OwnerMember == member);

    /// <summary>Whether both databases have one name for the two tables.</summary>
    public bool HasTableOf(EntityShape other) =>
        Table.Schema == other.Table.Schema
        && Table.Name == other.Table.Name
        && SqliteTable == other.SqliteTable;

    /// <summary>Whether either database has one name for the two, which is enough to refuse the second.</summary>
    public bool CollidesOnTableWith(EntityShape other) =>
        TableKeys.Of(Table, Database).Intersect(TableKeys.Of(other.Table, Database)).Any();

    /// <summary>Whether either database has one name for a table of a collection of each (048).</summary>
    public bool CollidesOnCollectionTableWith(EntityShape other) =>
        Keys(CollectionTables).Intersect(Keys(other.CollectionTables)).Any();

    /// <summary>
    /// Whether either database has one name for a table of the two, be it that of an entity or that of a collection.
    /// </summary>
    public bool SharesATableNameWith(EntityShape other) =>
        Keys(Tables).Intersect(Keys(other.Tables)).Any();

    /// <summary>Those of <paramref name="tables"/> that no database has one name for with any of <paramref name="others"/>.</summary>
    public IEnumerable<TableRef> Without(
        IEnumerable<TableRef> tables,
        IEnumerable<TableRef> others
    ) => tables.Where(x => !Keys(others).Intersect(Keys([x])).Any());

    /// <summary>What <paramref name="tables"/> are told apart by on the databases of the schema.</summary>
    public IEnumerable<string> Keys(IEnumerable<TableRef> tables) =>
        tables.SelectMany(x => TableKeys.Of(x, Database));
}

/// <summary>A member as the column that it is.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Column">The name of its column, or <see langword="null"/> for an all-shared reference with no column of its own.</param>
/// <param name="Type">The value type, or the name of the entity that a reference refers to.</param>
/// <param name="IsReference">Whether it refers to an entity.</param>
/// <param name="IsNullable">Whether the column may be missing.</param>
/// <param name="Default">The SQL of the default of the column, as PostgreSQL reads it.</param>
/// <param name="IsGenerated">Whether the database fills it at the insert.</param>
/// <param name="IsConcurrency">Whether it counts the writes of its row.</param>
internal sealed record MemberShape(
    string Name,
    string? Column,
    string Type,
    bool IsReference,
    bool IsNullable,
    string? Default,
    bool IsGenerated,
    bool IsConcurrency
)
{
    /// <summary>
    /// The columns of a reference to a key of several, each with the part that it holds, of which <see cref="Column"/>
    /// is the first; empty for a member of one column.
    /// </summary>
    public EquatableArray<KeptPart> Parts { get; init; } = new([]);

    /// <summary>
    /// The type of the column in PostgreSQL when it is not that of <see cref="Type"/> (044); none for a reference, whose
    /// columns take that of the key.
    /// </summary>
    public DatabaseColumnType? ColumnType { get; init; }

    /// <summary>The size that the type of the member says (079), or null.</summary>
    public TypeSize? Size { get; init; }

    /// <summary>The key parts written in <c>by (…)</c>, normalized; empty when referring by the primary key alone (086).</summary>
    public EquatableArray<string> KeyParts { get; init; } = new([]);

    /// <summary>The referenced target column names of this reference's own columns, in order (086).</summary>
    public EquatableArray<string> OwnReferenced { get; init; } = new([]);

    /// <summary>The session value that gives the column its default (041), or none.</summary>
    public string? SessionDefault { get; init; }

    /// <summary>The call of its <c>@default</c> (066), as it is written in one way, or null.</summary>
    public string? CallDefault { get; init; }

    /// <summary>What both databases compute the column from (116), with members in place of columns, or null.</summary>
    public string? Computed { get; init; }

    public bool IsComputed => Computed is not null;

    /// <summary>The delete rule declared by <c>@when_deleted</c> on a reference (084, 086).</summary>
    public ForeignKeyDeleteRule DeleteRule { get; init; }

    /// <summary>When the foreign key of a reference is checked, as <c>@checked_at</c> says (097).</summary>
    public ForeignKeyCheckTime CheckTime { get; init; }

    /// <summary>The name that a reference gives its foreign key, or null for the derived one.</summary>
    public string? ForeignKeyName { get; init; }

    /// <summary>Whether every part of this reference is shared with members of its owner (owns no column, 086).</summary>
    public bool IsAllShared => IsReference && Column is null;

    public IEnumerable<string> Columns =>
        Parts.Count > 0 ? Parts.Select(x => x.Column)
        : Column is null ? []
        : [Column];
}

/// <summary>The value type, column type, and size of a single-own-column reference (086).</summary>
internal sealed record ReferenceOwnColumn(
    string DslType,
    DatabaseColumnType? ColumnType,
    TypeSize? Size
);

internal enum ConstraintRole
{
    PrimaryKey,
    Unique,
    Check,
    Regex,
}

/// <summary>A constraint by what it says and by the name that the database has for it.</summary>
/// <param name="Role">What kind of constraint the database has.</param>
/// <param name="Members">The members of a key or of a <c>unique</c>, in order; that of a check of a member.</param>
/// <param name="Condition">What a check holds rows to, on both databases, with members in place of columns.</param>
/// <param name="Name">
/// The name that was given to it, or, when it is the one derived, what it is derived as: a column that is renamed takes
/// its derived names with it.
/// </param>
/// <param name="DatabaseName">The name that the database has for it.</param>
/// <param name="Declaration">The annotation it comes from; none for a key that no annotation names.</param>
internal sealed record ComparedConstraint(
    ConstraintRole Role,
    EquatableArray<string> Members,
    string Condition,
    string Name,
    string DatabaseName,
    ConstraintModel? Declaration
)
{
    /// <summary>The member that it is over alone; none when it is one of the entity.</summary>
    public string? OwnerMember => Members.Count == 1 ? Members[0] : null;

    /// <summary>
    /// The member that takes it away when it is altered, or null. The names of the declaration say it, as in a replay: two
    /// parts of one reference are two names, and a shared part is a column of another member.
    /// </summary>
    public string? RestatingMember =>
        Declaration is { Targets: { Count: > 0 } names }
            ? names.Count == 1
                ? PartName.MemberOf(names[0])
                : null
            : OwnerMember;

    /// <summary>
    /// The members that the declaration names, which take it away when they are kept: that of <c>reference.part</c> is the
    /// reference, whichever member has the column.
    /// </summary>
    public IEnumerable<string> NamedMembers =>
        Declaration is { Targets: { Count: > 0 } names }
            ? names.Select(PartName.MemberOf)
            : Members;

    /// <summary>Whether it is a <c>unique</c> that stays on the columns of the member when the member is kept.</summary>
    public bool StaysWith(string member) =>
        Role == ConstraintRole.Unique
        && OwnerMember == member
        && RestatingMember == member
        && PartLayout.Count == 0;

    /// <summary>
    /// What it has, column by column, when it takes a reference of several columns in any other way than whole and in
    /// their order; else empty.
    /// </summary>
    public EquatableArray<string> PartLayout { get; init; } = new([]);

    /// <summary>
    /// The part that each of its columns, or of those that its condition reads, holds of the key that a reference refers
    /// to, and nothing for a column of a value or of another member.
    /// </summary>
    public EquatableArray<string> HeldParts { get; init; } = new([]);

    private bool NamesAPart => Declaration?.NamedParts.Any() == true;

    public bool SaysTheSameAs(ComparedConstraint other) =>
        Role == other.Role
        && HeldPartsRule.IsMetBy(HeldParts, other.HeldParts, NamesAPart || other.NamesAPart)
        && Members.Equals(other.Members)
        && PartLayout.Equals(other.PartLayout)
        && Condition == other.Condition;

    public bool IsSameAs(ComparedConstraint other) => SaysTheSameAs(other) && Name == other.Name;
}

/// <summary>An index by what it says and by the name that the database has for it (063).</summary>
/// <param name="Says">Its key, its options and its condition on both databases, with members in place of columns.</param>
/// <param name="Name">The name that was given to it, or <c>(derived)</c>.</param>
/// <param name="DatabaseName">The name that PostgreSQL has for it, which a removal says.</param>
/// <param name="Declaration">The annotation it comes from.</param>
internal sealed record ComparedIndex(
    string Says,
    string Name,
    string DatabaseName,
    IndexModel Declaration
)
{
    /// <summary>
    /// What its key has, column by column with the directions, when it takes a reference of several columns in any other
    /// way than whole, in their order and in one direction; else empty (096).
    /// </summary>
    public EquatableArray<string> PartLayout { get; init; } = new([]);

    /// <summary>
    /// The part that each column of its key, and then of its condition, holds of the key that a reference refers to, and
    /// nothing for a column of a value or of another member.
    /// </summary>
    public EquatableArray<string> HeldParts { get; init; } = new([]);

    /// <summary>The other declarations of the entity that are this index, each with names of its own.</summary>
    public IReadOnlyList<IndexModel> Repeats { get; init; } = [];

    /// <summary>Every declaration that is this index, which a removal by its name takes together.</summary>
    public IEnumerable<IndexModel> Declarations => Repeats.Prepend(Declaration);

    public bool SaysTheSameAs(ComparedIndex other)
    {
        var isPartNamed = Declaration.NamesAPart || other.Declaration.NamesAPart;

        // Where neither names a part, the members say it all: the columns follow the references. The member that holds a
        // shared column still decides the order of the members, so a key that moves it writes the index anew.
        return Says == other.Says
            && (!isPartNamed || PartLayout.Equals(other.PartLayout))
            && HeldPartsRule.IsMetBy(HeldParts, other.HeldParts, isPartNamed);
    }

    public bool IsSameAs(ComparedIndex other) => SaysTheSameAs(other) && Name == other.Name;

    /// <summary>Whether two rows that the condition takes cannot have one value of that member, or of parts of it.</summary>
    public bool IsUniqueOver(string member) =>
        Declaration.IsUnique
        && Declaration
            .Members.SelectMany(x => x.ReadNames)
            .All(x => PartName.MemberOf(x) == member);
}
