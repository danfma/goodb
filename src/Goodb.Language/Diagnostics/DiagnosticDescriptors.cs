using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Diagnostics;

/// <summary>Stable diagnostic descriptors for the GoodbQL generator/analyzer (spec FR-004/FR-028).</summary>
internal static partial class DiagnosticDescriptors
{
    private const string Category = "GoodbQL";
}

/// <summary>An equatable, pipeline-safe description of a diagnostic (research §5).</summary>
/// <param name="Descriptor">The descriptor to report.</param>
/// <param name="Location">The source location, or <see langword="null"/> for a file-less diagnostic.</param>
/// <param name="MessageArgs">Message format arguments.</param>
internal sealed record DiagnosticInfo(
    DiagnosticDescriptor Descriptor,
    LocationInfo? Location,
    EquatableArray<string> MessageArgs
)
{
    /// <summary>
    /// Whether it is said of a limit that PostgreSQL alone has, by a parser, which does not know the databases of the
    /// project. What was read holds all the same where PostgreSQL never runs (095).
    /// </summary>
    public bool IsLimitOfPostgreSql { get; init; }

    /// <summary>Whether a <c>when</c> after the clause would take it away, so that it may follow from an unfinished one (100).</summary>
    public bool MayWaitForWhen { get; init; }

    /// <summary>What is added to the message where the text was read, such as how SQL is said to be SQL (061).</summary>
    public string? Note { get; init; }

    /// <summary>
    /// Marks a diagnostic wrapped in another code (such as <c>ORM239</c> for a migration data statement) as coming
    /// from a syntax form removed by a newer version (086).
    /// </summary>
    public bool MarksRemovedMigrationForm { get; init; }

    /// <summary>
    /// Whether this diagnostic reports a syntax form removed by a newer version (<c>ORM105</c>, <c>ORM655</c>,
    /// <c>ORM656</c>, or a migration data statement wrapped as <c>ORM239</c>), so the migration CLI can print upgrade
    /// instructions (086, 090).
    /// </summary>
    public bool IsRemovedMigrationForm =>
        MarksRemovedMigrationForm
        || Descriptor == DiagnosticDescriptors.RemovedDeclarationSyntax
        || Descriptor == DiagnosticDescriptors.MissingItemSeparator
        || Descriptor == DiagnosticDescriptors.CommaBetweenItems;

    /// <summary>
    /// Whether a project of these databases is told it: neither a limit of PostgreSQL where SQLite runs alone (095), nor
    /// a warning about SQLite where PostgreSQL does (077).
    /// </summary>
    public bool IsToldFor(TargetDatabase database) =>
        !(IsLimitOfPostgreSql && database.IsSqliteAlone())
        && !(IsWarningOfSqlite && database.IsPostgreSqlAlone());

    private bool IsWarningOfSqlite => Descriptor == DiagnosticDescriptors.AsciiOnlyCase;

    public bool IsError => Descriptor.DefaultSeverity == DiagnosticSeverity.Error;

    /// <summary>
    /// Whether it is an error other than a <c>todo</c> that is left, which is work to do in a file that may be read and
    /// written all the same.
    /// </summary>
    public bool IsErrorBesidesTodo =>
        IsError && Descriptor != DiagnosticDescriptors.UndecidedChange;

    /// <summary>The message of the descriptor with its arguments.</summary>
    public string Message
    {
        get
        {
            var said = string.Format(
                CultureInfo.InvariantCulture,
                Descriptor.MessageFormat,
                MessageArgs.Cast<object>().ToArray()
            );

            return Note is null ? said : $"{said}. {Note}";
        }
    }
}

/// <summary>An equatable, pipeline-safe source location over a GoodbQL file (research §5).</summary>
/// <param name="FilePath">The GoodbQL file path.</param>
/// <param name="TextSpan">The character span.</param>
/// <param name="LineSpan">The line/column span (zero-based).</param>
internal sealed record LocationInfo(string FilePath, TextSpan TextSpan, LinePositionSpan LineSpan);
