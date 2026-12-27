using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>What stands first in the parentheses of a condition, as far as it is read before the arguments.</summary>
/// <param name="Expression">The GoodbQL that is written without quotes.</param>
/// <param name="Text">The condition that is written in quotes, to be read once the arguments are.</param>
/// <param name="IsSql">Whether the text is SQL.</param>
/// <param name="IsLanguageWritten">Whether <c>language:</c> says what the text is.</param>
/// <param name="IsRead">False when what is written cannot be read, which is then reported.</param>
internal readonly record struct WrittenCondition(
    Expression? Expression,
    Token? Text,
    bool IsSql,
    bool IsLanguageWritten,
    bool IsRead
)
{
    /// <summary>What <c>language:</c> of an index says that is no language, which is refused at its <c>where:</c>.</summary>
    public Token? UnknownLanguage { get; init; }

    public static WrittenCondition None { get; } = new(null, null, false, false, true);

    public static WrittenCondition Unread { get; } = new(null, null, false, false, false);

    public static WrittenCondition Of(Expression expression) =>
        None with
        {
            Expression = expression,
        };

    public static WrittenCondition InQuotes(Token text, bool isSql, bool isLanguageWritten) =>
        None with
        {
            Text = text,
            IsSql = isSql,
            IsLanguageWritten = isLanguageWritten,
        };
}
