using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>A column of a table, and the member that it is, live or kept.</summary>
/// <param name="Member">The member.</param>
/// <param name="Definition">The column.</param>
/// <param name="Part">
/// The part of the key that the column holds, of a reference to a key of several; empty for a member of one column.
/// </param>
internal sealed record PhysicalColumn(string Member, ColumnDef Definition, string Part = "")
{
    /// <summary>
    /// The members from the target of a reference to a key of several to the value that the column holds, each in its
    /// entity, which a rename of any of them follows; empty for any other column, a kept one included.
    /// </summary>
    public EquatableArray<MemberKey> Path { get; init; } = new([]);
}

/// <summary>What the foreign key of a reference waits for, in a later statement of its migration.</summary>
internal enum ForeignKeyWait
{
    /// <summary>
    /// Nothing: the target is in the schema, and the reference fits it, or no later statement makes it fit.
    /// </summary>
    None,

    /// <summary>The target, which comes later. The key is over the columns of the reference.</summary>
    ForTarget,

    /// <summary>
    /// The reference to fit its target, whether that is there or comes later. The key is over the columns that the
    /// reference has where it fits (<see cref="BorrowedColumns"/>).
    /// </summary>
    ForReferenceToFit,
}

/// <summary>A foreign key that a table is to have, at once or after what it waits for.</summary>
internal sealed record PhysicalForeignKey(
    string Member,
    ForeignKeyDef Definition,
    int TargetId,
    IReadOnlyList<string> TargetMembers
)
{
    /// <summary>The members of the owner that hold shared parts of the key (040).</summary>
    public IReadOnlyList<string> SharedMembers { get; init; } = [];

    /// <summary>
    /// What it waits for in the state that its table was read from; those that wait are
    /// <see cref="PhysicalTable.AwaitedForeignKeys"/>. Of a key that is followed in a database it says nothing.
    /// </summary>
    public required ForeignKeyWait Wait { get; init; }
}

/// <summary>
/// An entity as the table that a database holds for it at one point of the migrations, what is kept of it included.
/// </summary>
/// <param name="Id">The same through every rename and move of the entity.</param>
/// <param name="Module">Its module.</param>
/// <param name="Declared">The table as a <c>CREATE TABLE</c> writes it, without its foreign keys.</param>
/// <param name="Columns">Its columns, those that are kept last.</param>
/// <param name="Constraints">
/// Every constraint that the table is declared with, the key that a column declares and the <c>unique</c>s of kept
/// columns among them. Which of them a database keeps is for <see cref="IDatabaseTranslation"/> to say.
/// </param>
/// <param name="References">The members that are live references, with a foreign key or waiting. One whose target has no
/// constraint over what it shares, or over what it names where it fits, has no foreign key, and is not among
/// them: a database that has its key drops it.</param>
/// <param name="ForeignKeys">Those of them whose target is in the schema at this point.</param>
internal sealed record PhysicalTable(
    int Id,
    string Module,
    CreateTableStatement Declared,
    IReadOnlyList<PhysicalColumn> Columns,
    IReadOnlyList<ConstraintDef> Constraints,
    IReadOnlySet<string> References,
    IReadOnlyList<PhysicalForeignKey> ForeignKeys
)
{
    /// <summary>
    /// The foreign keys that wait for a later statement of the migration, each of which says for what, for a database that
    /// declares a key with its table. A database that has one that waits for its reference to fit keeps it.
    /// </summary>
    public IReadOnlyList<PhysicalForeignKey> AwaitedForeignKeys { get; init; } = [];

    /// <summary>
    /// The entity that the table is part of: itself, or the owner of the collection whose table it is (048).
    /// </summary>
    public required int EntityId { get; init; }

    public TableRef Table => Declared.Table;

    /// <summary>
    /// The entity or the view that something else makes (049, 099), as it is declared; null for one of the project.
    /// </summary>
    public EntityModel? External { get; init; }

    /// <summary>The name that a declaration of an index of the entity has in the database (063), or null.</summary>
    public required Func<IndexModel, string?> IndexName { get; init; }

    /// <summary>The members of the primary key, in its order.</summary>
    public IReadOnlyList<string> KeyMembers =>
        [
            .. Constraints
                .Where(x => x.Kind == ConstraintIrKind.PrimaryKey)
                .SelectMany(x => x.Columns)
                .Select(x => Columns.First(c => c.Definition.Name == x).Member)
                .Distinct(),
        ];

    /// <summary>The table with a member of it under another name.</summary>
    public PhysicalTable WithMember(string member, string name) =>
        this with
        {
            Columns = [.. Columns.Select(x => x.Member == member ? x with { Member = name } : x)],
            References = References.Select(x => x == member ? name : x).ToHashSet(),
            ForeignKeys = Renamed(ForeignKeys, member, name),
            AwaitedForeignKeys = Renamed(AwaitedForeignKeys, member, name),
        };

    /// <summary>The first column of the member, or null.</summary>
    public PhysicalColumn? Column(string member) => Columns.FirstOrDefault(x => x.Member == member);

    private static IReadOnlyList<PhysicalForeignKey> Renamed(
        IReadOnlyList<PhysicalForeignKey> keys,
        string member,
        string name
    ) => [.. keys.Select(x => x.Member == member ? x with { Member = name } : x)];
}
