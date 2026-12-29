using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The values of the session that may be written (041).</summary>
internal static class SessionItems
{
    public static IEnumerable<Completion> Of(
        ExpectedSessionValue expected,
        CompletionSubject subject
    )
    {
        if (
            expected.DefaultReferenceType is { } reference
            && subject.Entities.Referred(subject.Module, reference) is not null
        )
        {
            return [];
        }

        return subject
            .SessionValues.Where(x => Fits(x, expected.TargetType, subject))
            .Select(x => new Completion(
                expected.IsAfterPrefix ? x.Name : SessionExpression.Prefix + x.Name,
                CompletionKind.SessionValue
            )
            {
                Detail = "session " + x.Type,
                ValueType = x.Type,
                Documentation = subject.CommentOf(x.Location),
            });
    }

    // By the type that the build gives it: one that the build refuses has none, and fits no member of a known type.
    private static bool Fits(
        SessionDeclaration session,
        string? targetType,
        CompletionSubject subject
    ) =>
        targetType is null
        || subject.Names.Sessions.Any(x =>
            x.Name == session.Name && ValueFit.Holds(targetType, x.DslType)
        );
}
