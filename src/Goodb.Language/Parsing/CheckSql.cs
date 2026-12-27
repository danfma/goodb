using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The SQL of a <c>check</c> (061), which Goodb writes as it is, in parentheses. It is known to stay in them for every
/// database that it is written for: nothing else of it is read.
/// </summary>
internal readonly record struct CheckSql
{
    private CheckSql(string value) => Value = value;

    public string Value { get; }

    /// <summary>
    /// The SQL, or <see langword="null"/> and what would take it out of its parentheses. A text of every database is
    /// read by the rules of each.
    /// </summary>
    /// <param name="text">The SQL, with the escapes of the schema already read.</param>
    /// <param name="database">The one database it is written for, or <see langword="null"/> for every one.</param>
    /// <param name="problem">What is wrong with it, or <see langword="null"/>.</param>
    public static CheckSql? TryFrom(string text, DatabaseName? database, out string? problem)
    {
        var databases = database is { } one ? [one] : DatabaseName.All;

        problem = ProblemOf(text, databases);

        return problem is null ? new CheckSql(text) : null;
    }

    public static implicit operator string(CheckSql self) => self.Value;

    /// <summary>
    /// Whether the SQL of PostgreSQL has the name outside its texts, quoted as an identifier or not, in any case of
    /// letters. It is not read further, so the name may be of something else.
    /// </summary>
    public bool MayName(string column)
    {
        for (var at = 0; at < Value.Length; )
        {
            var piece = SqlPieces.At(Value, at, isPostgreSql: true);

            var name = piece.Kind switch
            {
                SqlPieceKind.Word => Value.Substring(at, piece.End - at),
                SqlPieceKind.QuotedName when piece.IsClosed => Value.Substring(
                    at + 1,
                    piece.End - at - 2
                ),
                _ => null,
            };

            if (string.Equals(name, column, System.StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            at = piece.End;
        }

        return false;
    }

    private static string? ProblemOf(string text, IReadOnlyList<DatabaseName> databases)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "it is empty";
        }

        if (text.Contains("\0"))
        {
            return "it holds a NUL character";
        }

        foreach (var database in databases)
        {
            if (ProblemFor(text, database) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private static string? ProblemFor(string text, DatabaseName database)
    {
        var depth = 0;

        for (var at = 0; at < text.Length; )
        {
            var piece = SqlPieces.At(text, at, database == DatabaseName.PostgreSql);

            if (piece.Kind == SqlPieceKind.Comment)
            {
                return "a comment outside a quoted text would take what follows it";
            }

            if (!piece.IsClosed)
            {
                return $"the quote that starts with '{OpeningQuote(text, at)}' is not closed";
            }

            if (piece.Kind == SqlPieceKind.Symbol)
            {
                switch (text[at])
                {
                    case '(':
                        depth++;
                        break;
                    case ')' when depth == 0:
                        return "a ')' closes no '(' of its own";
                    case ')':
                        depth--;
                        break;
                    case ';':
                        return "a ';' outside a quoted text ends the statement";
                }
            }

            at = piece.End;
        }

        return depth == 0 ? null : "a '(' is not closed";
    }

    // The quote of an E'…' is after its E.
    private static char OpeningQuote(string text, int start) =>
        text[start] is 'e' or 'E' ? '\'' : text[start];
}
