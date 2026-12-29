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

/// <summary>A foreign key that a table is to have: that of a reference whose target is in the schema.</summary>
internal sealed record PhysicalForeignKey(
    string Member,
    ForeignKeyDef Definition,
    int TargetId,
    IReadOnlyList<string> TargetMembers
)
{
    /// <summary>
    /// Whether a <c>@foreign_key</c> declares it (076). No member is that key: <see cref="Member"/> is what it says, the
    /// target and the pairs of columns, and it is found again by them.
    /// </summary>
    public bool IsDeclared => Definition.IsDeclared;

    /// <summary>
    /// The members of the owner that hold shared parts of the key (040), or every member of a declared key.
    /// </summary>
    public IReadOnlyList<string> SharedMembers { get; init; } = [];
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
/// <param name="References">The members that are live references, with a foreign key or waiting for their target. One whose target has no
/// constraint over what it shares has no foreign key, and is not among them.</param>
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
    /// The foreign keys of the references whose target comes later in the migration, for a database that declares a key
    /// with its table.
    /// </summary>
    public IReadOnlyList<PhysicalForeignKey> AwaitedForeignKeys { get; init; } = [];

    /// <summary>
    /// The entity that the table is part of: itself, or the owner of the collection whose table it is (048).
    /// </summary>
    public required int EntityId { get; init; }

    public TableRef Table => Declared.Table;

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
