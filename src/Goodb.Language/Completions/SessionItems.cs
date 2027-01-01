using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The values of the session that may be written (041).</summary>
internal static class SessionItems
{
    /// <summary>
    /// Those of the module that is written, or else those of the module of the file, which are followed by those of every other
    /// one with its name (123) where nothing is written yet.
    /// </summary>
    public static IEnumerable<Completion> Of(
        ExpectedSessionValue expected,
        CompletionSubject subject
    )
    {
        if (expected is { IsAfterModule: true, Module: { } module })
        {
            return AfterModule(module, expected.TargetType, subject);
        }

        var own = ValuesOf(expected.Module ?? subject.Module, expected, subject);

        return expected.IsAfterPrefix
            ? own
            : own.Concat(
                subject.OtherModulesWithSession.SelectMany(x => ValuesOf(x, expected, subject))
            );
    }

    /// <summary>What stands after <c>module.</c> for the values of its session (123).</summary>
    public static IEnumerable<Completion> AfterModule(
        string module,
        string? targetType,
        CompletionSubject subject
    )
    {
        // The module of the file needs no name in front of its own.
        if (module == subject.Module)
        {
            return [];
        }

        var expected = new ExpectedSessionValue(IsAfterPrefix: true) { TargetType = targetType };

        return ValuesOf(module, expected, subject)
            .Select(x => x with { Label = SessionExpression.Prefix + x.Label });
    }

    /// <summary>The same in a <c>@default</c>, where a function of the module may stand too.</summary>
    public static IEnumerable<Completion> AfterModuleOfDefault(
        ExpectedFunction expected,
        CompletionSubject subject
    ) =>
        expected.IsOfDefault
            ? AfterModule(expected.Module, expected.DefaultValueType, subject)
            : [];

    private static IEnumerable<Completion> ValuesOf(
        string module,
        ExpectedSessionValue expected,
        CompletionSubject subject
    )
    {
        return subject
            .SessionValuesOf(module)
            .Where(x => Fits(module, x, expected.TargetType, subject))
            .Select(x => new Completion(
                expected.IsAfterPrefix
                    ? x.Name
                    : SessionName.InModule(module, x.Name).SeenFrom(subject.Module).Written,
                CompletionKind.SessionValue
            )
            {
                Detail = "session " + x.Type,
                ValueType = Resolved(module, x, subject)?.DslType ?? x.Type,
                Documentation = subject.CommentOf(x.Location),
            });
    }

    // By the type that the build gives it: one that the build refuses has none, and fits no member of a known type.
    private static bool Fits(
        string module,
        SessionDeclaration session,
        string? targetType,
        CompletionSubject subject
    ) =>
        targetType is null
        || Resolved(module, session, subject) is { } resolved
            && ValueFit.Holds(targetType, resolved.DslType);

    private static SessionValueModel? Resolved(
        string module,
        SessionDeclaration session,
        CompletionSubject subject
    ) =>
        subject.Names.SeenSessions.Named(
            SessionName.InModule(module, session.Name).SeenFrom(subject.Module)
        );
}
