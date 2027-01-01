using Goodb.Migrations.Translation.PostgreSql;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>
/// The statements of a view (099). <c>DROP VIEW</c> loses its owner, its privileges and its comments, so they are noted
/// before it, in a setting that ends with the transaction, and given back to the view that takes its place. What is
/// not given back, as a trigger, stops the migration.
/// </summary>
internal static class ViewSql
{
    // The SQLSTATE of a 'RAISE EXCEPTION' that names none.
    private const string RaisedException = "P0001";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    // Without a 'CASCADE': a view that no file knows stops the migration, with its name.
    public static IEnumerable<ChangeSql> Of(DropView change, StatementSource source)
    {
        var view = Renderer.QualifyTable(change.View);

        if (change.Note is { } note)
        {
            yield return new ChangeSql(Noting(view, change.Made, note), source)
            {
                RefusesWith = RaisedException,
            };
        }

        yield return new ChangeSql($"DROP {KindOf(change.Made)} {view}", source);
    }

    public static IEnumerable<ChangeSql> Of(MakeView change, StatementSource source)
    {
        var view = change.Wanted;

        if (view.IsMaterialized)
        {
            yield return new RefuseRowSecuritySql(
                Renderer.RefuseRowSecurityUnder(view.KeptRows),
                source
            );
        }

        yield return new MakeViewSql(PostgreSqlTranslation.Instance.Written(view), source);

        if (change.Note is { } note)
        {
            yield return new ChangeSql(
                GivingBack(Renderer.QualifyTable(change.View), KindOf(view), note),
                source
            );
        }
    }

    public static ChangeSql Of(RefuseRowSecurity change, StatementSource source) =>
        new RefuseRowSecuritySql(
            Renderer.RefuseRowSecurityUnderAny(
                [.. change.Views.Select(x => x.KeptRows)],
                change.Asked
            ),
            source
        );

    public static ChangeSql Of(RefreshView change, StatementSource source) =>
        new(Renderer.Render(new RefreshStatement(change.View, IsConcurrent: false)), source);

    private static string KindOf(ResolvedView view) =>
        view.IsMaterialized ? "MATERIALIZED VIEW" : "VIEW";

    // Those of its rules, which are made again with it.
    private static string NamesOfIndexes(ResolvedView view) =>
        $"ARRAY[{string.Join(", ", view.Indexes.Select(x => PostgreSqlText.Literal(x.Name)))}]::name[]";

    private static string Setting(ViewNote note) =>
        PostgreSqlText.Literal($"goodb.view_{note.Value}");

    // A view without privileges of its own has null for them, which is what a new one has.
    private static string Noting(string view, ResolvedView made, ViewNote note) =>
        PostgreSqlText.Block(
            $"""
            DECLARE
                lost text;
            BEGIN
                SELECT string_agg(x, ', ') INTO lost FROM (
                    SELECT format('the trigger %I', tgname) FROM pg_trigger WHERE tgrelid = {PostgreSqlText.Literal(
                view
            )}::regclass AND NOT tgisinternal
                    UNION ALL SELECT format('the rule %I', rulename) FROM pg_rewrite WHERE ev_class = {PostgreSqlText.Literal(
                view
            )}::regclass AND rulename <> '_RETURN'
                    UNION ALL SELECT format('the default of %I', a.attname) FROM pg_attrdef d JOIN pg_attribute a ON a.attrelid = d.adrelid AND a.attnum = d.adnum WHERE d.adrelid = {PostgreSqlText.Literal(
                view
            )}::regclass
                    UNION ALL SELECT format('the option %I', o.option_name) FROM pg_class c, pg_options_to_table(c.reloptions) o WHERE c.oid = {PostgreSqlText.Literal(
                view
            )}::regclass AND o.option_name <> 'security_invoker'
                    UNION ALL SELECT format('the index %I', c.relname) FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE i.indrelid = {PostgreSqlText.Literal(
                view
            )}::regclass AND c.relname <> ALL ({NamesOfIndexes(made)})
                ) AS found(x);
                IF lost IS NOT NULL THEN
                    RAISE EXCEPTION 'The view % has to be made again, and would lose %; remove it in a ''sql'' block before, and add it again after', {PostgreSqlText.Literal(
                view
            )}, lost;
                END IF;
                PERFORM set_config({Setting(note)}, (
                    SELECT json_build_object(
                        'owner', pg_get_userbyid(c.relowner),
                        'comment', obj_description(c.oid, 'pg_class'),
                        'privileges', (
                            SELECT json_agg(json_build_object(
                                'to', CASE a.grantee WHEN 0 THEN NULL ELSE pg_get_userbyid(a.grantee) END,
                                'what', a.privilege_type,
                                'grantable', a.is_grantable
                            )) FROM aclexplode(c.relacl) a
                        ),
                        'columns', (
                            SELECT json_agg(json_build_object(
                                'name', t.attname,
                                'comment', col_description(c.oid, t.attnum),
                                'privileges', (
                                    SELECT json_agg(json_build_object(
                                        'to', CASE a.grantee WHEN 0 THEN NULL ELSE pg_get_userbyid(a.grantee) END,
                                        'what', a.privilege_type,
                                        'grantable', a.is_grantable
                                    )) FROM aclexplode(t.attacl) a
                                )
                            )) FROM pg_attribute t WHERE t.attrelid = c.oid AND t.attnum > 0 AND NOT t.attisdropped
                        ),
                        'has_privileges', c.relacl IS NOT NULL
                    )::text
                    FROM pg_class c WHERE c.oid = {PostgreSqlText.Literal(view)}::regclass
                ), true);
            END
            """
        );

    // What 'ALTER DEFAULT PRIVILEGES' gave the new view goes first: it was not on the one that was there.
    private static string GivingBack(string view, string kind, ViewNote note) =>
        PostgreSqlText.Block(
            $"""
            DECLARE
                noted json := current_setting({Setting(note)})::json;
                made regclass := {PostgreSqlText.Literal(view)}::regclass;
                given record;
                part record;
            BEGIN
                IF noted->>'owner' <> (SELECT pg_get_userbyid(relowner) FROM pg_class WHERE oid = made) THEN
                    EXECUTE format('ALTER {kind} %s OWNER TO %I', made, noted->>'owner');
                END IF;
                FOR given IN
                    SELECT DISTINCT a.grantee AS id, c.relowner AS owner
                    FROM pg_class c, aclexplode(c.relacl) a WHERE c.oid = made
                LOOP
                    IF given.id <> given.owner OR (noted->>'has_privileges')::boolean THEN
                        EXECUTE format('REVOKE ALL ON %s FROM %s', made,
                            CASE given.id WHEN 0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(given.id)) END);
                    END IF;
                END LOOP;
                IF (noted->>'has_privileges')::boolean THEN
                    EXECUTE format('REVOKE ALL ON %s FROM %I', made, noted->>'owner');
                END IF;
                IF json_typeof(noted->'privileges') = 'array' THEN
                    FOR given IN SELECT * FROM json_to_recordset(noted->'privileges') AS x("to" text, what text, grantable boolean) LOOP
                        EXECUTE format('GRANT %s ON %s TO %s%s', given.what, made,
                            coalesce(quote_ident(given."to"), 'PUBLIC'),
                            CASE WHEN given.grantable THEN ' WITH GRANT OPTION' ELSE '' END);
                    END LOOP;
                END IF;
                IF noted->>'comment' IS NOT NULL THEN
                    EXECUTE format('COMMENT ON {kind} %s IS %L', made, noted->>'comment');
                END IF;
                FOR part IN
                    SELECT x.* FROM json_to_recordset(noted->'columns') AS x(name text, comment text, privileges json)
                    JOIN pg_attribute t ON t.attrelid = made AND t.attname = x.name AND t.attnum > 0 AND NOT t.attisdropped
                LOOP
                    IF part.comment IS NOT NULL THEN
                        EXECUTE format('COMMENT ON COLUMN %s.%I IS %L', made, part.name, part.comment);
                    END IF;
                    IF json_typeof(part.privileges) = 'array' THEN
                        FOR given IN SELECT * FROM json_to_recordset(part.privileges) AS x("to" text, what text, grantable boolean) LOOP
                            EXECUTE format('GRANT %s (%I) ON %s TO %s%s', given.what, part.name, made,
                                coalesce(quote_ident(given."to"), 'PUBLIC'),
                                CASE WHEN given.grantable THEN ' WITH GRANT OPTION' ELSE '' END);
                        END LOOP;
                    END IF;
                END LOOP;
            END
            """
        );
}
