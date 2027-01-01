using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>What the annotations of one declaration say.</summary>
/// <param name="Constraints">In the order written.</param>
/// <param name="Column">The column that <c>@column</c> names.</param>
/// <param name="Table">The table that <c>@table</c> names.</param>
/// <param name="Schema">The database schema that <c>@table</c> or <c>@schema</c> names.</param>
/// <param name="IsGenerated">Whether <c>@generated</c> says that the database fills the column.</param>
/// <param name="Default">The value that <c>@default</c> gives an insert that leaves the member out.</param>
internal sealed record DeclaredAnnotations(
    IReadOnlyList<ConstraintModel> Constraints,
    string? Column = null,
    string? Table = null,
    string? Schema = null,
    bool IsGenerated = false,
    MemberDefault? Default = null
)
{
    /// <summary>The policies of an entity (041), in the order written.</summary>
    public IReadOnlyList<PolicyModel> Policies { get; init; } = [];

    /// <summary>The indexes (063), in the order written.</summary>
    public IReadOnlyList<IndexModel> Indexes { get; init; } = [];

    /// <summary>The type that <c>@postgres::column_type</c> gives the column (044), and where it stands.</summary>
    public DeclaredColumnType? ColumnType { get; init; }

    /// <summary>Whether <c>@materialized</c> says that the view keeps its rows (099).</summary>
    public bool IsMaterialized { get; init; }

    /// <summary>Whether <c>@pure</c> says that a function gives the same for the same arguments (111).</summary>
    public bool IsPure { get; init; }

    /// <summary>What <c>@stored</c> says of a computed member (116), or null.</summary>
    public DeclaredStorage? Stored { get; init; }

    /// <summary>What <c>@csharp</c> says of a scalar (045), or null.</summary>
    public DeclaredCSharpType? CSharp { get; init; }

    /// <summary>What <c>@when_deleted</c> says of a reference (084), or null.</summary>
    public DeclaredDeleteRule? DeleteRule { get; init; }

    /// <summary>Where <c>@checked_at(commit)</c> stands on a reference (097), or null.</summary>
    public LocationInfo? CheckedAtCommitLocation { get; init; }

    /// <summary>What <c>@foreign_key(name: "…")</c> says of a reference, or null.</summary>
    public WrittenForeignKeyName? ForeignKeyName { get; init; }
}

/// <summary>That the database keeps a computed member (116).</summary>
/// <param name="Expression">What it computes, which a migration writes; null in an <c>extension</c>, which has a body.</param>
/// <param name="Location">Where the annotation stands.</param>
internal sealed record DeclaredStorage(Expression? Expression, LocationInfo Location);

/// <summary>A delete rule as declared on a reference (084).</summary>
internal sealed record DeclaredDeleteRule(ForeignKeyDeleteRule Rule, LocationInfo Location);

/// <summary>A column type as declared.</summary>
internal sealed record DeclaredColumnType(DatabaseColumnType Type, LocationInfo Location)
{
    /// <summary>Whether <c>force: true</c> skips the table of the types that the values may be kept in (079).</summary>
    public bool IsForced { get; init; }
}

/// <summary>The C# names that <c>@csharp</c> gives.</summary>
/// <param name="Type">The type of the user.</param>
/// <param name="Converter">What converts it, which is the type where no converter is named.</param>
internal sealed record DeclaredCSharpType(string Type, string Converter);
