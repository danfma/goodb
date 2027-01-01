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
internal sealed record DatabaseRefusal(
    DiagnosticDescriptor Descriptor,
    System.Func<bool, string>? Explanation = null
)
{
    public string[] ArgumentsFor(bool isNamedAsRule) =>
        Explanation is null ? [] : [Explanation(isNamedAsRule)];
}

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
    public const string NoOverlap = "no_overlap";
    public const string WhenDeleted = "when_deleted";
    public const string ForeignKey = "foreign_key";
    public const string CheckedAt = "checked_at";
    public const string Materialized = "materialized";
    public const string Pure = "pure";
    public const string Stored = "stored";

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
                // A policy is a rule wherever it was written.
                _ =>
                    "'sqlite::policy' is refused: SQLite has no policy; write 'postgres::policy' to run on SQLite without the isolation"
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
                isNamedAsRule =>
                    $"{RuleNaming.Quoted(isNamedAsRule, "sqlite::index")} is refused: write "
                    + $"{RuleNaming.Quoted(isNamedAsRule, "index")} for an index of every database, or "
                    + RuleNaming.Quoted(isNamedAsRule, "postgres::index")
            )
        ),
        new(
            NoOverlap,
            null,
            Databases: [DatabaseName.PostgreSql],
            Refusal: new(
                DiagnosticDescriptors.InvalidAnnotationOrTarget,
                isNamedAsRule => NoOverlapOfPostgreSqlAlone(isNamedAsRule, $"sqlite::{NoOverlap}")
            )
        )
        {
            RequiresDatabase = true,
        },
        new(WhenDeleted, null, IsArgumentRequired: true),
        new(ForeignKey, null),
        new(CheckedAt, null, IsArgumentRequired: true),
        new(Materialized, null),
        new(Pure, null),
        new(Stored, null),
    ];

    public static IReadOnlyList<AnnotationDefinition> Definitions => All;

    /// <summary>Whether it is written after the type of a member, when it is no rule of an entity.</summary>
    public static bool IsOfAMember(string name) =>
        Find(name)?.Constraint is not null
        || name
            is Column
                or Generated
                or Default
                or ColumnType
                or WhenDeleted
                or ForeignKey
                or CheckedAt;

    /// <summary>
    /// Whether it is an index of the table, whose parentheses hold members and a <c>where:</c>. Of <c>unique</c> only its
    /// arguments say so.
    /// </summary>
    public static bool ReadsAsAnIndex(string name) => name is Index or Unique or NoOverlap;

    /// <summary>What is said of a <c>no_overlap</c> that is not written as one of PostgreSQL (108).</summary>
    public static string NoOverlapOfPostgreSqlAlone(bool isNamedAsRule, string written) =>
        $"{RuleNaming.Quoted(isNamedAsRule, written)} is refused: PostgreSQL alone can refuse periods that overlap; write "
        + RuleNaming.Quoted(isNamedAsRule, $"postgres::{NoOverlap}(…)");

    /// <summary>The name of the annotation that declares a constraint of that kind.</summary>
    public static string NameOf(ConstraintKind kind) => All.First(x => x.Constraint == kind).Name;

    public static AnnotationDefinition? Find(string name) =>
        All.FirstOrDefault(x => x.Name == name);

    /// <summary>
    /// Every name, in order, as an error lists them: where a rule is written, those of the rules alone.
    /// </summary>
    public static string Listed(bool isOfRules) =>
        string.Join(
            ", ",
            All.Where(x => !isOfRules || RuleNaming.IsEntityRule(x.Name))
                .Select(x => RuleNaming.Quoted(isOfRules, x.Name))
                .OrderBy(x => x, System.StringComparer.Ordinal)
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
