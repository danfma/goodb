using Goodb.Abstractions.Migrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The tables of this project that a migration artifact can hold (014): it has no policy (041), and a schema with one is
/// refused whole.
/// </summary>
internal static class ArtifactSchema
{
    private const string Isolated = "isolation";

    public static SchemaSnapshot Current
    {
        get
        {
            var all = SchemaSnapshotRegistry.Current!;

            return all with
            {
                Schemas = [.. all.Schemas.Where(x => x != Isolated)],
                Tables = [.. all.Tables.Where(x => !x.ReadsSession)],
            };
        }
    }
}
