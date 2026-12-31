using System.Linq;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>
/// The name a function has in a database (042): <c>name</c> or <c>schema.name</c>. Each part is written quoted as an
/// identifier, so nothing in it is SQL.
/// </summary>
internal readonly record struct DatabaseFunctionName
{
    private DatabaseFunctionName(string? schema, string name)
    {
        Schema = schema;
        Name = name;
    }

    public string? Schema { get; }

    public string Name { get; }

    /// <summary>
    /// What PostgreSQL would not keep of the name, or null: it cuts a longer identifier without an error, which would
    /// call another function.
    /// </summary>
    public string? LimitOfPostgreSql =>
        ConstraintNames.Fits(Name) && (Schema is null || ConstraintNames.Fits(Schema))
            ? null
            : $"a part of the name is longer than {ConstraintNames.NameBytes} bytes";

    /// <summary>The name that <paramref name="text"/> is, or null with what is wrong with it.</summary>
    public static DatabaseFunctionName? Read(string text, out string? problem)
    {
        var parts = text.Split('.');

        problem =
            parts.Length > 2 ? "the name is 'name' or 'schema.name'"
            : parts.Any(x => x.Length == 0) ? "a part of the name is empty"
            : text.Any(BreaksALine) ? "the name has a control character"
            : null;

        return problem is not null ? null
            : parts.Length == 2 ? new DatabaseFunctionName(parts[0], parts[1])
            : new DatabaseFunctionName(schema: null, parts[0]);
    }

    /// <summary>The name as <see cref="Read"/> takes it.</summary>
    public override string ToString() => Schema is { } schema ? $"{schema}.{Name}" : Name;

    // The separators of lines and of paragraphs are no control characters for .NET, and end a line of C# all the same.
    private static bool BreaksALine(char character) =>
        char.IsControl(character) || character is '\u2028' or '\u2029';
}
