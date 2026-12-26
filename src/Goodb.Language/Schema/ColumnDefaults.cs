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

    /// <summary>
    /// A collection of values without any (037), as PostgreSQL reads it for an array and for <c>jsonb</c> alike.
    /// </summary>
    public const string EmptyCollection = "'{}'";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Null for a member that has none.</summary>
    public static string? Of(PropertyModel member) =>
        member.Fill switch
        {
            MemberFill.Version => "0",
            MemberFill.Default when ValueCollectionType.Of(member.DslType) is not null =>
                EmptyCollection,
            MemberFill.Default when member.Default is { } value && IsAccepted(member, value) =>
                Literal(member.DslType, value),
            _ => null,
        };

    /// <summary>
    /// The literal that stands for <paramref name="literal"/>, which PostgreSQL reads, where an array is a JSON text:
    /// the empty value of a column that PostgreSQL holds as an array is written in another way. A text column may have
    /// the same literal as its default, which stays.
    /// </summary>
    public static string WithArraysAsJson(string literal, string dslType) =>
        literal == EmptyCollection && ValueCollectionType.Of(dslType) is { IsMap: false }
            ? "'[]'"
            : literal;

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
