using System.Globalization;
using System.Text;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>
/// Temporarily lifts <c>FORCE ROW LEVEL SECURITY</c> around a migration statement only for tables where
/// <c>pg_class.relforcerowsecurity</c> is true at execution time and the current role does not bypass RLS, then
/// restores only the tables that were lifted in the same transaction (082).
/// </summary>
internal static class ForceRowSecuritySql
{
    private const string LiftedSetting = "goodb.lifted_force";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    public static IEnumerable<ChangeSql> Wrap(
        IReadOnlyList<TableRef> tables,
        StatementSource source,
        ChangeSql statement
    )
    {
        if (tables.Count == 0)
        {
            yield return statement;
            yield break;
        }

        yield return new ChangeSql(Lift(tables), source);
        yield return statement;
        yield return new ChangeSql(Restore(tables), source);
    }

    private static string Lift(IReadOnlyList<TableRef> tables)
    {
        var checks = new StringBuilder();

        for (var i = 0; i < tables.Count; i++)
        {
            var qualified = Renderer.QualifyTable(tables[i]);
            var regclass = PostgreSqlText.Literal(qualified);

            checks.Append(
                CultureInfo.InvariantCulture,
                $"""
                        IF EXISTS (SELECT 1 FROM pg_catalog.pg_class WHERE oid = {regclass}::regclass AND relforcerowsecurity) THEN
                            {Renderer.UnforceRowSecurity(tables[i])};
                            _lifted := _lifted || '{i},';
                        END IF;

                """
            );
        }

        return PostgreSqlText.Block(
            $"""
            DECLARE
                _lifted text := ',';
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_roles WHERE rolname = current_user AND (rolsuper OR rolbypassrls)) THEN
            {checks.ToString().TrimEnd('\r', '\n')}
                END IF;
                PERFORM pg_catalog.set_config('{LiftedSetting}', _lifted, true);
            END
            """
        );
    }

    private static string Restore(IReadOnlyList<TableRef> tables)
    {
        var restores = new StringBuilder();

        for (var i = 0; i < tables.Count; i++)
        {
            restores.Append(
                CultureInfo.InvariantCulture,
                $"""
                    IF pg_catalog.strpos(_lifted, ',{i},') > 0 THEN
                        {Renderer.ForceRowSecurity(tables[i])};
                    END IF;

                """
            );
        }

        return PostgreSqlText.Block(
            $"""
            DECLARE
                _lifted text := COALESCE(pg_catalog.current_setting('{LiftedSetting}', true), '');
            BEGIN
            {restores.ToString().TrimEnd('\r', '\n')}
                PERFORM pg_catalog.set_config('{LiftedSetting}', '', true);
            END
            """
        );
    }
}
