using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>An annotation that exists.</summary>
/// <param name="Name">Its name after <c>@</c>.</param>
/// <param name="Constraint">The constraint it declares, or <see langword="null"/> when it declares none.</param>
/// <param name="IsArgumentRequired">
/// Whether one that declares no constraint needs its positional argument.
/// </param>
/// <param name="Databases">
/// The databases it may be written for, as <c>@database::name</c> (spec 028); none for one that concerns the model.
/// </param>
/// <param name="Refusal">What is said of a prefix of another database, when it takes some.</param>
internal sealed record AnnotationDefinition(
    string Name,
    ConstraintKind? Constraint,
    bool IsArgumentRequired = false,
    IReadOnlyList<DatabaseName>? Databases = null,
    DatabaseRefusal? Refusal = null
)
{
    public IReadOnlyList<DatabaseName> Databases { get; } = Databases ?? [];

    /// <summary>Whether it is said of one database alone, and so is written with its prefix.</summary>
    public bool RequiresDatabase { get; init; }

    /// <summary>Whether a condition stands first in its parentheses.</summary>
    public bool HasCondition =>
        Constraint == ConstraintKind.Check || Name == AnnotationCatalog.Policy;

    /// <summary>Whether what it says may read a value of the session (041).</summary>
    public bool ReadsSession { get; init; }

    /// <summary>Whether what it takes may be the call of a function of the database (066).</summary>
    public bool CallsFunctions { get; init; }
}

/// <summary>The error of an annotation that is written for a database which has no such thing.</summary>
internal sealed record DatabaseRefusal(DiagnosticDescriptor Descriptor, params string[] Arguments);

/// <summary>The annotations of GoodbQL.</summary>
internal static class AnnotationCatalog
{
    public const string Column = "column";
    public const string Table = "table";
    public const string Schema = "schema";
    public const string Generated = "generated";
    public const string Default = "default";
    public const string Policy = "policy";
    public const string Setting = "setting";
    public const string ColumnType = "column_type";
    public const string CSharp = "csharp";
    public const string Index = "index";
    public const string Unique = "unique";
    public const string WhenDeleted = "when_deleted";

    /// <summary>A foreign key that no reference declares (076).</summary>
    public const string ForeignKey = "foreign_key";

    /// <summary>The argument of a foreign key that says what a delete of the target does (076).</summary>
    public const string OnDelete = "on_delete";

    /// <summary>The argument of a policy that names the roles it is for (065).</summary>
    public const string Roles = "to";

    /// <summary>The argument of a policy that names the one command it is for (069).</summary>
    public const string Command = "for";

    /// <summary>The argument of a policy that holds the owner of the table too (082).</summary>
    public const string Force = "force";

    private static readonly AnnotationDefinition[] All =
    [
        new("primary", ConstraintKind.Primary),
        new("concurrency", ConstraintKind.Concurrency),
        new("unique", ConstraintKind.Unique),
        new("check", ConstraintKind.Check, Databases: DatabaseName.All),
        new("one_of", ConstraintKind.OneOf),
        new("max", ConstraintKind.Max),
        new("min", ConstraintKind.Min),
        new("max_exclusive", ConstraintKind.MaxExclusive),
        new("min_exclusive", ConstraintKind.MinExclusive),
        new("max_length", ConstraintKind.MaxLength),
        new("min_length", ConstraintKind.MinLength),
        new("length", ConstraintKind.Length),
        new("range", ConstraintKind.Range),
        new("regex", ConstraintKind.Regex),
        new(Column, null, IsArgumentRequired: true),
        new(Table, null),
        new(Schema, null, IsArgumentRequired: true),
        new(Generated, null),
        new(Default, null, IsArgumentRequired: true) { ReadsSession = true, CallsFunctions = true },
        new(
            Policy,
            null,
            Databases: [DatabaseName.PostgreSql],
            Refusal: new(
                DiagnosticDescriptors.InvalidPolicy,
                "'@sqlite::policy' is refused: SQLite has no policy; write '@postgres::policy' to run on SQLite without the isolation"
            )
        )
        {
            ReadsSession = true,
        },
        new(Setting, null, IsArgumentRequired: true),
        new(
            ColumnType,
            null,
            IsArgumentRequired: true,
            Databases: [DatabaseName.PostgreSql],
            Refusal: new(DiagnosticDescriptors.SqliteColumnType)
        )
        {
            RequiresDatabase = true,
        },
        new(CSharp, null, IsArgumentRequired: true),
        new(
            Index,
            null,
            Databases: [DatabaseName.PostgreSql],
            Refusal: new(
                DiagnosticDescriptors.InvalidIndexOption,
                "'@sqlite::index' is refused: write '@index' for an index of every database, or '@postgres::index'"
            )
        ),
        new(WhenDeleted, null, IsArgumentRequired: true),
        new(ForeignKey, null, IsArgumentRequired: true),
    ];

    public static IReadOnlyList<AnnotationDefinition> Definitions => All;

    /// <summary>The name of the annotation that declares a constraint of that kind.</summary>
    public static string NameOf(ConstraintKind kind) => All.First(x => x.Constraint == kind).Name;

    public static AnnotationDefinition? Find(string name) =>
        All.FirstOrDefault(x => x.Name == name);

    /// <summary>Every name, in order, as an error lists them.</summary>
    public static string Listed() =>
        string.Join(
            ", ",
            All.Select(x => $"'@{x.Name}'").OrderBy(x => x, System.StringComparer.Ordinal)
        );

    /// <summary>The name that takes the fewest edits to reach from <paramref name="name"/>.</summary>
    public static string ClosestTo(string name) =>
        All.OrderBy(x => Edits(name, x.Name)).First().Name;

    // Levenshtein distance, one row at a time.
    private static int Edits(string from, string to)
    {
        var row = Enumerable.Range(0, to.Length + 1).ToArray();

        for (var i = 1; i <= from.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;

            for (var j = 1; j <= to.Length; j++)
            {
                var above = row[j];
                var substitution = diagonal + (from[i - 1] == to[j - 1] ? 0 : 1);
                row[j] = System.Math.Min(substitution, System.Math.Min(above, row[j - 1]) + 1);
                diagonal = above;
            }
        }

        return row[to.Length];
    }
}
