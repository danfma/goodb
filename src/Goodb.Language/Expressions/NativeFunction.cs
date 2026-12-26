using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// A function of a library that GoodbQL calls. This is the table of them: whatever reads a call asks it which there
/// are.
/// </summary>
/// <param name="Library">What stands before <c>::</c>.</param>
/// <param name="Name">What stands after it.</param>
/// <param name="Type">The type of the result.</param>
/// <param name="Sql">What a statement computes for it.</param>
internal sealed record NativeFunction(string Library, string Name, GoodbType Type, SqlExpr Sql)
{
    /// <summary>The clock of the database.</summary>
    public static NativeFunction Now { get; } =
        new("std", "now", GoodbType.DateTime, new NowExpr());

    /// <summary>The call as it is written.</summary>
    public string Call => Written(Library, Name);

    /// <summary>
    /// Whether a member of <paramref name="target"/> takes the result when the call alone is assigned to it. A
    /// <c>String</c> takes an instant so, as the text each database writes it.
    /// </summary>
    public bool ConvertsWhenAssignedTo(GoodbType target) =>
        Type.ConvertsTo(target) || (Type == GoodbType.DateTime && target == GoodbType.String);

    public static NativeFunction? Find(string? library, string name) =>
        library == Now.Library && name == Now.Name ? Now : null;

    /// <summary>The function that <paramref name="value"/> is a call of and nothing more, parentheses aside.</summary>
    public static NativeFunction? CalledAlone(Expression? value) =>
        value?.Unwrapped is FunctionExpression call ? Find(call.Library, call.Name) : null;

    /// <summary>What an author is told about a call of a function that there is not.</summary>
    public static string Unknown(string library, string name) =>
        $"'{Written(library, name)}' does not exist; the only function is {Now.Call}";

    private static string Written(string library, string name) => $"{library}::{name}()";
}
