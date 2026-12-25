using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Authoring;

/// <summary>What keeps from writing a file of the migrations, of what is wrong with them.</summary>
internal static class WritingRefusals
{
    /// <summary>
    /// Whether that is a reason to write no file. A 'todo' is work that is left, which a file that is written may hold.
    /// </summary>
    public static bool KeepsFromWriting(DiagnosticInfo problem) =>
        problem.IsError && problem.Descriptor != DiagnosticDescriptors.UndecidedChange;
}
