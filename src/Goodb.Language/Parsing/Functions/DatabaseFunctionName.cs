using System.Linq;
using System.Text;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>
/// The name a function has in a database (042): <c>name</c> or <c>schema.name</c>. Each part is written quoted as an
/// identifier, so nothing in it is SQL.
/// </summary>
internal readonly record struct DatabaseFunctionName
{
    // PostgreSQL cuts a longer identifier without an error, which would call another function.
    private const int MaxBytes = 63;

    private DatabaseFunctionName(string? schema, string name)
    {
        Schema = schema;
        Name = name;
    }

    public string? Schema { get; }

    public string Name { get; }

    /// <summary>The name as it is declared.</summary>
    public string Written => Schema is null ? Name : Schema + "." + Name;

    /// <summary>Whether <paramref name="text"/> names a function, or else what is wrong with it.</summary>
    public static bool TryFrom(string text, out DatabaseFunctionName name, out string problem)
    {
        name = default;
        var parts = text.Split('.');

        problem =
            parts.Length > 2 ? "the name is 'name' or 'schema.name'"
            : parts.Any(x => x.Length == 0) ? "a part of the name is empty"
            : text.Any(char.IsControl) ? "the name has a control character"
            : parts.Any(x => Encoding.UTF8.GetByteCount(x) > MaxBytes)
                ? $"a part of the name is longer than {MaxBytes} bytes"
            : string.Empty;

        if (problem.Length > 0)
        {
            return false;
        }

        name =
            parts.Length == 2
                ? new DatabaseFunctionName(parts[0], parts[1])
                : new DatabaseFunctionName(schema: null, parts[0]);

        return true;
    }
}
