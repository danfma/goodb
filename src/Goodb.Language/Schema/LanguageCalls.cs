using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Which of the calls that a schema writes alone, as <c>now()</c> in a <c>@default</c> and <c>lower(email)</c> in an index or
/// a check, are of the language (105): those of a name that the module declares no function of.
/// </summary>
/// <param name="declares">Whether the module where they are written declares a function of the name.</param>
internal sealed class LanguageCalls(System.Func<string, bool> declares)
{
    /// <summary>
    /// Whether the calls come as the parser of a migration reads them, which gives the language a name that it knows before
    /// what the module declares is known.
    /// </summary>
    public bool AreAsWritten { get; init; }

    public PropertyModel Of(PropertyModel member) =>
        member with
        {
            Default = member.Default is { } value ? Of(value) : null,
            Kept = member.Kept?.WithCalls(Of),
            Constraints = Of(member.Constraints),
        };

    public EquatableArray<ConstraintModel> Of(EquatableArray<ConstraintModel> constraints) =>
        constraints.Any(x => x.Check is not null)
            ? new EquatableArray<ConstraintModel>([.. constraints.Select(Of)])
            : constraints;

    /// <summary>The constraint, whose check (124) is refused where a call of it stays one of the module.</summary>
    public ConstraintModel Of(ConstraintModel constraint) =>
        constraint.Check is { } check ? constraint with { Check = OfCheck(check) } : constraint;

    private Expression OfCheck(Expression part)
    {
        var told = part.WithChildren(OfCheck);

        return told is FunctionExpression call ? Of(call) : told;
    }

    public MemberDefault Of(MemberDefault value)
    {
        var name = LanguageFunctions.Now.Name;

        if (value.IsNow)
        {
            return value with { IsClockHidden = declares(name) };
        }

        return
            value.Call is { Library: null, UsesColons: false, Arguments.Count: 0 } call
            && call.Name == name
            && !declares(name)
            ? value with
            {
                IsNow = true,
                Call = null,
            }
            : value;
    }

    public IndexModel Of(IndexModel index) => index.WithCalls(Of);

    // One that is written with 'std.' and does not need it is the same call as one that is written alone.
    private FunctionExpression Of(FunctionExpression call)
    {
        // A file from before the durations (126) means the function of its module by such a name.
        if (
            AreAsWritten
            && call.IsNamedAlone
            && LanguageFunctions.Find(call.Name) is { Duration: not null }
            && declares(call.Name)
        )
        {
            return call with { Library = null, IsNamedAlone = false };
        }

        var isOfLanguage =
            call.Library == LanguageFunctions.Library
            || call is { Library: null, UsesColons: false }
                && LanguageFunctions.Find(call.Name) is not null
                && !declares(call.Name);

        return isOfLanguage
            ? call with
            {
                Library = LanguageFunctions.Library,
                IsNamedAlone = !declares(call.Name),
            }
            : call;
    }
}
