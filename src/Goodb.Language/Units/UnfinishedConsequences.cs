using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Units;

/// <summary>
/// Which of what the rules say of a unit only follows from what is not finished of it (036), so that it is not said.
/// </summary>
internal static class UnfinishedConsequences
{
    public static bool Explains(this UnfinishedParts unfinished, DiagnosticInfo diagnostic) =>
        (unfinished.Parameters && FollowsFromAParameterLeftOut(diagnostic.Descriptor))
        || (unfinished.End is { } end && FollowsFromTheEnd(end, diagnostic));

    // A name that the list did not give is no parameter, and may be the name of a member.
    private static bool FollowsFromAParameterLeftOut(DiagnosticDescriptor rule) =>
        rule == DiagnosticDescriptors.UnknownName
        || rule == DiagnosticDescriptors.UnqualifiedMember
        || rule == DiagnosticDescriptors.InvalidGuard;

    private static bool FollowsFromTheEnd(CutShortEnd end, DiagnosticInfo diagnostic)
    {
        var rule = diagnostic.Descriptor;
        var at = diagnostic.Location?.TextSpan.Start;

        // 'session' alone may be the start of 'session::name', and an aggregate name the start of 'name(…)'.
        if (rule == DiagnosticDescriptors.UnknownName && at >= end.UnfinishedPrefixFrom)
        {
            return true;
        }

        // 'when' may follow the whole of it.
        if (rule == DiagnosticDescriptors.MissingWithoutWhen || diagnostic.MayWaitForWhen)
        {
            return at >= end.From;
        }

        // A value alone may be one side of a comparison, and a collection may be what a method is called on.
        if (
            rule == DiagnosticDescriptors.InvalidOperand
            || rule == DiagnosticDescriptors.ConditionWithoutMember
            || rule == DiagnosticDescriptors.InvalidCollectionUse
            // A record alone may be what a member is read of.
            || rule == DiagnosticDescriptors.MisplacedRecord
            // An entity key alone may be one side of a comparison, or the receiver of '.part' (086).
            || rule == DiagnosticDescriptors.SeveralColumnsForOneValue
            || rule == DiagnosticDescriptors.ReferenceComparedWithPlainValue
            || rule == DiagnosticDescriptors.IncompatibleKeyTypes
        )
        {
            return at >= end.OperandFrom;
        }

        return rule == DiagnosticDescriptors.UnknownQueryColumn && at >= end.PathFrom;
    }
}
