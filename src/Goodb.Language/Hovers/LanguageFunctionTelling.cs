using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Hovers;

/// <summary>What a function of the language does, as a hover says it (105).</summary>
internal static class LanguageFunctionTelling
{
    /// <param name="written">Its name, or that with <c>std.</c> or the <c>std::</c> that was before it.</param>
    public static (string Declaration, string Comment)? Of(string written) =>
        LanguageFunctions.Find(written.Substring(written.LastIndexOfAny(['.', ':']) + 1))
            is { } function
            ? (function.Signature, function.Summary)
            : null;
}
