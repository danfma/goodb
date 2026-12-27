using System.Globalization;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The value that a column has when an insert gives none, as SQL: that of <c>@default</c>, or 0 for a
/// <c>@concurrency</c> member (029). Like the literals of a check, it is what PostgreSQL reads, and the SQLite
/// renderers rewrite what SQLite does not. A value that the schema validator refuses is no value: the commands of the
/// entity are still generated, and must not stop the generator.
/// </summary>
internal static class ColumnDefaults
{
    /// <summary>The instant of the statement.</summary>
    public const string Now = "now()";

    /// <summary>A collection of values without any, but a <c>Map</c> (037).</summary>
    public const string EmptyArray = "empty_array()";

    /// <summary>A <c>Map</c> without entries: the one literal that both databases read.</summary>
    private const string EmptyMap = "'{}'";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Null for a member that has none.</summary>
    public static string? Of(PropertyModel member) =>
        member.Fill switch
        {
            MemberFill.Version => "0",
            MemberFill.Default when ValueCollectionType.Of(member.DslType) is { } collection =>
                collection.IsMap ? EmptyMap : EmptyArray,
            // Its value is of the session or of a function: the table says it apart (TableLowering).
            MemberFill.Default when member.Default is { Session: not null } => null,
            MemberFill.Default when member.Default is { Call: not null } => null,
            MemberFill.Default when member.Default is { } value && IsAccepted(member, value) =>
                Literal(member.DslType, value),
            _ => null,
        };

    private static bool IsAccepted(PropertyModel member, MemberDefault value) =>
        value.IsNow || ConstraintArguments.DefaultProblem(member, value) is null;

    private static string Literal(string dslType, MemberDefault value)
    {
        var text = value.Text;

        return value.IsNow
            ? Now
            : dslType switch
            {
                "Bool" => text.ToUpperInvariant(),
                "Byte" or "Short" or "Int" or "Long" => long.Parse(text, Invariant)
                    .ToString(Invariant),
                // The double that SQLite holds has to be the one that a bound 'float' becomes.
                "Float" => ((double)float.Parse(text, Invariant)).ToString("G17", Invariant),
                "Double" => double.Parse(text, Invariant).ToString("R", Invariant),
                // A text, so that SQLite does not make a floating-point number of it first.
                "Decimal" => Quoted(
                    decimal.Parse(text, NumberStyles.Float, Invariant).ToString(Invariant)
                ),
                "Uuid" when UuidLiteral.TryParse(text, out var id) => UuidLiteral.Sql(id),
                "DateTime" when InstantLiteral.TryParse(text, out var ticks) => InstantLiteral.Sql(
                    ticks
                ),
                "LocalDateTime" when LocalDateTimeLiteral.TryParse(text, out var ticks) =>
                    LocalDateTimeLiteral.Sql(ticks),
                "Date" when DateLiteral.TryParse(text, out var date) => DateLiteral.Sql(date),
                "Time" when TimeLiteral.TryParse(text, out var ticks) => TimeLiteral.Sql(ticks),
                _ => Quoted(text),
            };
    }

    private static string Quoted(string text) => "'" + text.Replace("'", "''") + "'";
}
