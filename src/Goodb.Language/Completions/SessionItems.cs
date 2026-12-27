using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The values of the session that may be written (041).</summary>
internal static class SessionItems
{
    public static IEnumerable<Completion> Of(
        ExpectedSessionValue expected,
        CompletionSubject subject
    ) =>
        subject.SessionValues.Select(x => new Completion(
            expected.IsAfterPrefix ? x.Name : SessionExpression.Prefix + x.Name,
            CompletionKind.SessionValue
        )
        {
            Detail = "session " + x.Type,
            ValueType = x.Type,
            Documentation = subject.CommentOf(x.Location),
        });
}
