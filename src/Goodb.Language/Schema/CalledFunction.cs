using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The function that a call of the schema means: that of a default (066, 072) or of an index (101).</summary>
/// <param name="Function">The declaration, or null when there is none, or when it was refused itself.</param>
/// <param name="Problem">Why it means none; null too when what is wrong is said of the declaration.</param>
internal sealed record CalledFunction(DatabaseFunction? Function, string? Problem)
{
    /// <param name="call">The call, as written.</param>
    /// <param name="functions">The functions that the module of the entity may call.</param>
    public static CalledFunction Of(FunctionExpression call, DeclaredFunctions functions)
    {
        var module = call.Library ?? functions.Module;
        var declared = functions.Find(module, call.Name);

        if (
            declared is null
            && !call.UsesColons
            && functions.WrittenCalled.Contains(DeclaredFunctions.WrittenKey(module, call.Name))
        )
        {
            return Refused(
                $"'{call.Name}' is written in GoodbQL, and only a function that the database has is called here"
            );
        }

        // The clock is asked for as a function of a database would be.
        if (declared is null && call.Name == LanguageFunctions.Now.Name)
        {
            // The module of a call without '::' may be one that the composition gave it, which nobody wrote.
            var written = call.UsesColons ? call.Written : call.Name;

            return Refused(
                $"'{written}' does not exist; the clock is '{LanguageFunctions.Now.Qualified}()'"
            );
        }

        // An index has told a call of the language from one of the module before, so that this is of a default.
        if (
            declared is null
            && !call.UsesColons
            && call.Name == LanguageFunctions.InstantOfPlace.Name
        )
        {
            return Refused($"'{call.Name}' gives no default; {ReasonsOfNoCall.StoreTheInstant}");
        }

        // 'postgres' and 'sqlite' name a database, which no module is.
        if (call.UsesColons && DatabaseName.Named(call.Library!) is not null)
        {
            return Refused(
                $"declare 'function {call.Name}(…): … = {call.Library}::\"{call.Name}\"' in the module, and write '{call.Name}(…)'"
            );
        }

        if (call.UsesColons)
        {
            return Refused(
                $"write '{call.Library}.{call.Name}(…)'; '::' is not written before the module of a function"
            );
        }

        if (declared is not { } function)
        {
            return Refused($"'{call.Name}' is not declared as a function of module '{module}'");
        }

        if (function.GivesNothing)
        {
            return Refused($"'{call.Name}' gives no value here: {ReasonsOfNoCall.GivesNoValue}");
        }

        return new CalledFunction(function.IsBroken ? null : function, null);
    }

    private static CalledFunction Refused(string problem) => new(null, problem);
}
