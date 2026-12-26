using Goodb.PostgreSql;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>Why a migration cannot have an extension (043): <c>ORM252</c> to <c>ORM254</c>.</summary>
internal static class ExtensionRefusals
{
    /// <summary>What a person does once it is settled.</summary>
    public const string Again = "run apply again";

    public static MigrationRefusal Of(ExtensionProblem problem)
    {
        var descriptor = problem.Kind switch
        {
            ExtensionProblemKind.Elsewhere => DiagnosticDescriptors.ExtensionElsewhere,
            ExtensionProblemKind.NotAllowed => DiagnosticDescriptors.ExtensionNotAllowed,
            _ => DiagnosticDescriptors.ExtensionNotAvailable,
        };

        return MigrationRefusal.Of(descriptor, problem.Message);
    }
}
