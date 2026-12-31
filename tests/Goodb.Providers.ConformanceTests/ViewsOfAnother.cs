using Goodb.Migrations.Applying;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Makes the external views of migrations (099) as another project would have, with no row in them.</summary>
internal static class ViewsOfAnother
{
    public static async Task MakeAsync(AppliedDatabase database, PreparedDirectory migrations)
    {
        var renderer = PostgreSqlRenderer.Instance;

        foreach (var view in Of(migrations))
        {
            var columns = view.Columns.Select(x =>
                $"NULL::{renderer.ColumnTypeName(x.Definition)} AS {renderer.Quote(x.Definition.Name)}"
            );

            await database.ExecuteAsync(
                $"CREATE SCHEMA IF NOT EXISTS {renderer.Quote(view.Table.Schema!)}; "
                    + $"CREATE VIEW {renderer.QualifyTable(view.Table)} AS SELECT {string.Join(", ", columns)} WHERE false"
            );
        }
    }

    public static async Task MakeAsync(SqliteAppliedDatabase database, PreparedDirectory migrations)
    {
        var renderer = SqliteRenderer.Instance;

        foreach (var view in Of(migrations))
        {
            var columns = view.Columns.Select(x => $"NULL AS {renderer.Quote(x.Definition.Name)}");

            await database.ExecuteAsync(
                $"CREATE VIEW {renderer.QualifyTable(view.Table)} AS SELECT {string.Join(", ", columns)} WHERE false"
            );
        }
    }

    private static IEnumerable<PhysicalTable> Of(PreparedDirectory migrations) =>
        PhysicalLowering
            .ExternalTablesOf(migrations.Directory.Replayed.Final, migrations.Directory.Convention)
            .Where(x => x.External!.IsView);
}
