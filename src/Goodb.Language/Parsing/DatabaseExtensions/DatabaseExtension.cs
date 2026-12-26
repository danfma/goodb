using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.DatabaseExtensions;

/// <summary>An extension of PostgreSQL that a schema declares (043).</summary>
/// <param name="Name">Its name, as the database has it.</param>
/// <param name="Schema">The database schema of its objects.</param>
/// <param name="Location">Where it is named.</param>
internal sealed record DatabaseExtension(
    DatabaseIdentifier Name,
    DatabaseIdentifier Schema,
    LocationInfo Location
)
{
    /// <summary>The database schema of one that says none.</summary>
    public const string DefaultSchema = "public";
}
