using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>
/// Tells a policy that reads another session value of the same setting and type (123): the condition that the database holds is
/// the same, whichever module declares the value. <c>force:</c> is of the table and not of the condition (082).
/// Two settings that differ by case are two here, though the database reads one: its text of the policy would change.
/// </summary>
internal static class SettingsOfPolicy
{
    private static readonly SessionName AnyValue = SessionName.Own("any");

    /// <param name="old">The policy that the migrations give.</param>
    /// <param name="before">The session values that it may read.</param>
    /// <param name="now">That of the schema.</param>
    /// <param name="after">The session values that this one may read.</param>
    public static bool AreOneWithoutForce(
        PolicyModel old,
        IReadOnlyList<SessionValueModel> before,
        PolicyModel now,
        IReadOnlyList<SessionValueModel> after
    )
    {
        var mine = SessionReads.Of(old).Select(before.Named).ToList();
        var theirs = SessionReads.Of(now).Select(after.Named).ToList();

        return mine.Count == theirs.Count
            && mine.Zip(theirs, AreOne).All(x => x)
            && WithoutSessions(old).IsSameWithoutForce(WithoutSessions(now));
    }

    /// <summary>
    /// Whether a policy says the same as another but for a session value, which is of another module, and for <c>force:</c>. It
    /// takes the place of the other: who has the value of the one module may not have that of the other.
    /// </summary>
    public static bool ReadsAnotherModule(PolicyModel old, PolicyModel now) =>
        WithoutSessions(old).IsSameWithoutForce(WithoutSessions(now))
        && SessionReads
            .Of(old)
            .Zip(SessionReads.Of(now), (one, two) => one.Module != two.Module)
            .Any(x => x);

    private static bool AreOne(SessionValueModel? one, SessionValueModel? two) =>
        one is not null
        && two is not null
        && one.Setting == two.Setting
        && one.DslType == two.DslType;

    // Each value stands for any: they are compared in the order in which they are read.
    private static PolicyModel WithoutSessions(PolicyModel policy) =>
        policy with
        {
            Condition = WithoutSessions(policy.Condition),
        };

    private static Expression WithoutSessions(Expression expression) =>
        expression is SessionExpression session
            ? session with
            {
                Value = AnyValue,
            }
            : expression.WithChildren(WithoutSessions);
}
