using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The name of a role of PostgreSQL that a policy can be for (065).</summary>
internal readonly record struct RoleName
{
    private RoleName(string value) => Value = value;

    public string Value { get; }

    /// <summary>
    /// What PostgreSQL would not keep of the name, or null: it cuts a longer one, which would be that of another role.
    /// </summary>
    public string? LimitOfPostgreSql =>
        ConstraintNames.Fits(Value)
            ? null
            : $"the role '{Value}' is longer than the {ConstraintNames.NameBytes} bytes that PostgreSQL keeps of a name";

    /// <summary>The role that <paramref name="name"/> names, or <paramref name="fault"/> says why it is none.</summary>
    public static bool TryFrom(string name, out RoleName role, out string fault)
    {
        fault = FaultOf(name);
        role = fault.Length == 0 ? new RoleName(name) : default;

        return fault.Length == 0;
    }

    public override string ToString() => Value;

    private static string FaultOf(string name)
    {
        // Control characters divide the lists of names that reach the database, and a line ends a text of C# and a comment.
        if (name.Length == 0 || HasControlCharacter(name))
        {
            return "'to:' takes the name of a role as a text, as in to: \"dispatcher\", or several, as in "
                + "to: (\"relay\", \"dispatcher\"), without control characters";
        }

        return name is "public" or "none"
            ? $"'{name}' is no role: a policy for every role has no 'to:'"
            : string.Empty;
    }

    private static bool HasControlCharacter(string name)
    {
        foreach (var character in name)
        {
            if (char.IsControl(character) || CSharpLexicalRules.IsNewLine(character))
            {
                return true;
            }
        }

        return false;
    }
}
