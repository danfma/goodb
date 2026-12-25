using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// The names in a generated unit method, where the parameters and <c>with</c> bindings of the unit, named freely, share
/// the scope with what the generator declares. The generator's names start with <see cref="ReservedPrefix"/>, which a
/// unit may not use (ORM117).
/// </summary>
internal static class MethodScope
{
    public const string ReservedPrefix = ReservedNames.Prefix;
    public const string Query = ReservedPrefix + "query";
    public const string Statement = ReservedPrefix + "statement";
    public const string Command = ReservedPrefix + "command";
    public const string Writer = ReservedPrefix + "writer";
    public const string Sql = ReservedPrefix + "sql";
    public const string Conditions = ReservedPrefix + "conds";
    public const string Position = ReservedPrefix + "p";
    public const string Index = ReservedPrefix + "i";
    public const string Placeholder = ReservedPrefix + "Ph";
    public const string Session = ReservedPrefix + "session";
    public const string Transaction = ReservedPrefix + "transaction";
    public const string Disposal = ReservedPrefix + "disposal";
    public const string Result = ReservedPrefix + "result";
    public const string CastPrefix = ReservedPrefix + "castTo";
    public const string CollationPrefix = ReservedPrefix + "collate";
    public const string CollectionReaderPrefix = ReservedPrefix + "Read";
    public const string KeyComparerPrefix = ReservedPrefix + "KeyOf";

    private const string PublicCancellationToken = "cancellationToken";

    /// <summary>The C# identifier of a parameter or binding: escaped where C# gives the word another meaning.</summary>
    public static string Identifier(string name) =>
        name == "_"
        || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None
        || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None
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
