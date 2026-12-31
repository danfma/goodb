using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>The changes of the functions of the database that one module has in its migrations (066).</summary>
/// <param name="before">Those that the migrations give.</param>
/// <param name="callerOf">
/// What calls the function of that name in what the migrations give, a default, an index (101) or a view (099); null when nothing
/// does.
/// </param>
/// <param name="isCalledByWaitingView">
/// Whether a view that calls the function of that name does not change before a person decides what is left.
/// </param>
internal sealed class FunctionLines(
    IReadOnlyList<DatabaseFunction> before,
    System.Func<string, FunctionCaller?> callerOf,
    System.Func<string, bool> isCalledByWaitingView
)
{
    /// <summary>
    /// What takes them to those of the schema. A function comes into the migrations with the first default, index
    /// or view that calls it, and goes only as a person writes it, but for one that moved to another module, which
    /// <see cref="MovedFunctionClosing"/> ends.
    /// </summary>
    /// <param name="declared">The functions that the schema declares.</param>
    /// <param name="called">The names of those that a default, an index or a view of the schema calls.</param>
    public IEnumerable<ChangeLine> To(
        IReadOnlyList<DatabaseFunction> declared,
        IReadOnlyCollection<string> called
    )
    {
        foreach (var function in declared)
        {
            if (before.FirstOrDefault(x => x.Name == function.Name) is not { } old)
            {
                if (called.Contains(function.Name))
                {
                    yield return new ChangeLine($"create {FunctionText.Of(function)}");
                }

                continue;
            }

            if (FunctionText.Of(old) != FunctionText.Of(function))
            {
                yield return Altered(old, function);
            }
        }

        foreach (var function in before.Where(x => declared.All(y => y.Name != x.Name)))
        {
            yield return new ChangeLine(
                string.Empty,
                callerOf(function.Name) is { } caller
                    ?
                    [
                        $"The schema no longer declares this function, which {caller.Said} still calls.",
                        "After the change that ends that, write:",
                        $"drop function {function.Name}",
                    ]
                    :
                    [
                        "The schema no longer declares this function. To remove it, write:",
                        $"drop function {function.Name}",
                    ]
            );
        }
    }

    // What a default calls it with is held to the signature, so a new one is for a person to order with the defaults. A view is
    // held to it at the end of the migration, which has the new view too.
    private ChangeLine Altered(DatabaseFunction before, DatabaseFunction after)
    {
        var line = $"alter {FunctionText.Of(after)}";

        return
            FunctionText.Signature(before) != FunctionText.Signature(after)
            && callerOf(after.Name) is { } caller
            && (caller.Place != CallPlace.View || isCalledByWaitingView(after.Name))
            ? new ChangeLine(
                string.Empty,
                [
                    $"{caller.SaidFirst} calls '{after.Name}', whose parameters or result the schema declares anew; decide,",
                    "then write:",
                    line,
                ]
            )
            : new ChangeLine(line);
    }
}
