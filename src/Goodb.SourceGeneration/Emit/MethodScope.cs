using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// The names in a generated unit method, where the parameters and <c>with</c> bindings of the unit, named freely, share
/// the scope with what the generator declares. The generator's names start with <see cref="ReservedPrefix"/>, which a
/// unit may not use (ORM117).
/// </summary>
internal static class MethodScope
{
    public const string ReservedPrefix = "__";
    public const string Query = "__query";
    public const string Statement = "__statement";
    public const string Command = "__command";
    public const string Writer = "__writer";
    public const string Sql = "__sql";
    public const string Conditions = "__conds";
    public const string Position = "__p";
    public const string Index = "__i";
    public const string Placeholder = "__Ph";

    private const string PublicCancellationToken = "cancellationToken";

    /// <summary>The C# identifier of a parameter or binding: escaped where C# gives the word another meaning.</summary>
    public static string Identifier(string name) =>
        name is "_" or "await" || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None
            ? "@" + name
            : name;

    /// <summary>
    /// The name of the method's cancellation token. Callers may pass it by name, so it changes only for a unit that
    /// declares that very name.
    /// </summary>
    public static string CancellationToken(IEnumerable<string> declaredNames) =>
        declaredNames.Contains(PublicCancellationToken)
            ? ReservedPrefix + PublicCancellationToken
            : PublicCancellationToken;
}
