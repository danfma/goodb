using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The names a unit may not use.</summary>
internal static class ReservedNames
{
    /// <summary>What the names the generator declares in a unit method start with (ORM117).</summary>
    public const string Prefix = "__";

    /// <summary>
    /// Why nothing is called <paramref name="name"/>, or null: <c>std.x</c> and <c>session.x</c> mean one thing everywhere,
    /// and <c>pg</c> is kept for a module of the language (105).
    /// </summary>
    public static string? OfLanguage(string name) =>
        name is LanguageFunctions.Library or SessionExpression.Library or "pg"
            ? $"'{name}.' starts a name of the language"
            : null;
}
