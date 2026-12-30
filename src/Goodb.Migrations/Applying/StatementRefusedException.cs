using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Applying;

/// <summary>
/// A statement that is not run, or a migration that is not committed, for what the database holds: nothing of it takes
/// effect.
/// </summary>
/// <param name="diagnostic">Which diagnostic, one whose message takes the migration and what is wrong.</param>
/// <param name="problem">What is wrong.</param>
/// <param name="cited">The texts in <paramref name="problem"/> that are not of Goodb, exactly as they stand there.</param>
internal sealed class StatementRefusedException(
    DiagnosticDescriptor diagnostic,
    string problem,
    IReadOnlyList<string>? cited = null
) : Exception(problem)
{
    public IReadOnlyList<string> Cited { get; } = cited ?? [];

    public DiagnosticDescriptor Diagnostic { get; } = diagnostic;
}
