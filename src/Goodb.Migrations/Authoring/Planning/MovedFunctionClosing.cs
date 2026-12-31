using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// Ends a migration with what closes the former declaration of each function that moved (072). It is judged on what the
/// migrations give with that migration, since only then are its defaults the ones that stay.
/// </summary>
internal static class MovedFunctionClosing
{
    /// <param name="plan">The migration as planned.</param>
    /// <param name="after">What the migrations give with it.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <param name="target">The databases that the project says its schema runs on (077).</param>
    public static MigrationPlan Of(
        MigrationPlan plan,
        SchemaState after,
        NamingConvention convention,
        TargetDatabase target = TargetDatabase.Every
    )
    {
        var replayed = new ReplayedSchema(after, convention, target);
        var closing = new MigrationText();

        // A module that the migration keeps takes its functions with it.
        var live = plan.MovedFunctions.Where(x => replayed.Live.Module(x.Module) is not null);

        foreach (var function in live)
        {
            if (LineOf(function, replayed) is { } line)
            {
                closing.Add(function.Module, line);
            }
        }

        return plan with
        {
            Statements = closing.Following(plan.Statements),
            MovedFunctions = [],
        };
    }

    // It is dropped where nothing calls it. Where something still does, a person is asked once: by the migration that
    // takes the last member off it. While a member calls it, its entity has a change to come, and what is kept may call
    // it for good: then there is nothing to write.
    private static ChangeLine? LineOf(MovedFunction function, ReplayedSchema after)
    {
        var drop = $"drop function {function.Name}";

        if (!after.Calls(function.Module, function.Name))
        {
            return new ChangeLine(drop);
        }

        var isLeftToWhatIsKept =
            function.WasCalledByMember
            && !after.IsCalledByLiveMember(function.Module, function.Name);

        return isLeftToWhatIsKept
            ? new ChangeLine(
                "todo",
                [
                    "The schema declares this function in another module now, and what the migrations give still",
                    "calls this one: a kept column or a kept entity calls it.",
                    "After the change that ends that, write:",
                    drop,
                ]
            )
            : null;
    }
}
