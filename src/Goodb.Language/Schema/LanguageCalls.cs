using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Which of the calls that a schema writes alone, as <c>now()</c> in a <c>@default</c> and <c>lower(email)</c> in an index,
/// are of the language (105): those of a name that the module declares no function of.
/// </summary>
/// <param name="declares">Whether the module where they are written declares a function of the name.</param>
internal sealed class LanguageCalls(System.Func<string, bool> declares)
{
    public PropertyModel Of(PropertyModel member) =>
        member switch
        {
            { Default: { } value } => member with { Default = Of(value) },
            { Kept: { } kept } => member with { Kept = kept.WithCalls(Of) },
            _ => member,
        };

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
