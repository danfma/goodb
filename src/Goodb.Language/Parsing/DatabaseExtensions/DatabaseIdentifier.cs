using System.Linq;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.DatabaseExtensions;

/// <summary>
/// The name of an extension, or of the database schema of its objects (043). It is written quoted as an identifier, so
/// nothing in it is SQL.
/// </summary>
internal readonly record struct DatabaseIdentifier
{
    private DatabaseIdentifier(string value) => Value = value;

    public string Value { get; }

    /// <summary>
    /// What PostgreSQL would not keep of the name, or null: it cuts a longer identifier without an error, which would
    /// name something else.
    /// </summary>
    public string? LimitOfPostgreSql =>
        ConstraintNames.Fits(Value)
            ? null
            : $"the name is longer than {ConstraintNames.NameBytes} bytes";

    /// <summary>The identifier that <paramref name="text"/> is, or null with what is wrong with it.</summary>
    public static DatabaseIdentifier? Read(string text, out string? problem)
    {
        problem =
            string.IsNullOrWhiteSpace(text) ? "the name is empty"
            : text.Any(BreaksALine) ? "the name has a control character"
            : null;

        return problem is null ? new DatabaseIdentifier(text) : null;
    }

    // The separators of lines and of paragraphs are no control characters for .NET, and end a line all the same.
    private static bool BreaksALine(char character) =>
        char.IsControl(character) || character is '\u2028' or '\u2029';

    public static implicit operator string(DatabaseIdentifier self) => self.Value;
}
