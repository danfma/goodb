using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// What a call that is a command of a mutation may name (110): a function of the database that gives nothing, and no
/// <c>with</c> around it. One that nothing declares is told of where its arguments are read.
/// </summary>
internal static class CallRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        CommandModel mutation,
        string module,
        EntityCatalog entities
    ) =>
        mutation
            .Others.Append(new PrecedingCommand(Binding: null, mutation))
            .Where(x => x.Command.Call is not null)
            .Select(x => ProblemOf(x.Command.Call!, x.Binding is not null, module, entities))
            .OfType<DiagnosticInfo>();

    private static DiagnosticInfo? ProblemOf(
        FunctionExpression call,
        bool isBound,
        string module,
        EntityCatalog entities
    )
    {
        var declaredBy = call.Library ?? module;
        var function = entities.Functions.Find(declaredBy, call.Name);

        if (function is { IsBroken: true })
        {
            return null;
        }

        var onlyComputes =
            !call.IsOfTheDatabase
            || entities.Functions.Written.Find(declaredBy, call.Name) is not null;

        if (isBound && (onlyComputes || function is not null))
        {
            return Refused(
                call,
                "a 'with'",
                function is { GivesNothing: true }
                    ? ReasonsOfNoCall.NothingToHold
                    : ReasonsOfNoCall.HeldByNoCommand
            );
        }

        return onlyComputes ? Refused(call, "a mutation by itself", ReasonsOfNoCall.OnlyComputes)
            : function is { GivesNothing: false }
                ? Refused(call, "a mutation by itself", ReasonsOfNoCall.ValueNotRead)
            : null;
    }

    private static DiagnosticInfo Refused(FunctionExpression call, string place, string reason) =>
        new(
            DiagnosticDescriptors.FunctionNotCalledHere,
            call.Location,
            new EquatableArray<string>([call.Written, place, reason])
        );
}
