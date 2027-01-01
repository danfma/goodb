using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Functions;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>What PostgreSQL has a function as: <c>VOLATILE</c>, or <c>STABLE</c> or <c>IMMUTABLE</c> (111).</summary>
/// <param name="Signature">The function as an <c>ALTER FUNCTION</c> names it, with the schema that was found.</param>
/// <param name="IsVolatile">Whether it may give another value at each call.</param>
/// <param name="IsOfAnother">Whether it is of PostgreSQL itself or of an extension, which no migration alters.</param>
internal sealed record PostgreSqlFunctionMark(string Signature, bool IsVolatile, bool IsOfAnother)
{
    /// <summary>
    /// The overload of the very types, or else those of the name that take so many arguments; none where there is none.
    /// </summary>
    public static async ValueTask<IReadOnlyList<PostgreSqlFunctionMark>> OfAsync(
        IDbSession session,
        DatabaseFunctionName name,
        IReadOnlyList<FunctionParameter> parameters,
        CancellationToken cancellationToken
    )
    {
        var rows = session.QueryAsync(
            new AdmittedStatement(new SqlStatement(Question(name, parameters))),
            static x => new PostgreSqlFunctionMark(
                x.GetValue<string>(0),
                x.GetValue<bool>(1),
                x.GetValue<bool>(2)
            ),
            cancellationToken
        );

        var found = new List<PostgreSqlFunctionMark>();

        await foreach (var mark in rows.ConfigureAwait(false))
        {
            found.Add(mark);
        }

        return found;
    }

    /// <summary>What is said of a <c>@pure</c> function, or null where its mark agrees or nothing is known of it.</summary>
    public static string? Warning(
        DeclaredFunction declared,
        IReadOnlyList<PostgreSqlFunctionMark> marks
    )
    {
        if (!marks.Any(x => x.IsVolatile))
        {
            return null;
        }

        var function = $"'{declared.Module}.{declared.Function.Name}' is declared '@pure', and ";

        if (marks.Any(x => !x.IsVolatile))
        {
            return function
                + "the database has several functions that it may be, VOLATILE and not, so it cannot be told which one is called. "
                + "Declare the types that the function has.";
        }

        if (marks.Any(x => x.IsOfAnother))
        {
            return function + "the database has it as VOLATILE. Remove '@pure'.";
        }

        var lines = string.Join(" ", marks.Select(x => $"ALTER FUNCTION {x.Signature} STABLE;"));

        return function
            + $"the database has it as VOLATILE. If it changes nothing, run `{lines}` in a 'postgres::sql' block of a migration; "
            + "else remove '@pure'.";
    }

    private static string Question(
        DatabaseFunctionName name,
        IReadOnlyList<FunctionParameter> parameters
    )
    {
        var written = name.Schema is { } schema
            ? PostgreSqlText.Identifier(schema) + "." + PostgreSqlText.Identifier(name.Name)
            : PostgreSqlText.Identifier(name.Name);

        var types = string.Join(", ", parameters.Select(PostgreSqlColumnCasts.TypeOf));

        var isInSchema = name.Schema is { } named
            ? $"n.nspname = {PostgreSqlText.Literal(named)}"
            : "pg_catalog.pg_function_is_visible(p.oid)";

        return $"""
            WITH exact AS (SELECT pg_catalog.to_regprocedure({PostgreSqlText.Literal(
                $"{written}({types})"
            )})::oid AS oid)
            SELECT pg_catalog.format('%I.%I(%s)', n.nspname, p.proname, pg_catalog.oidvectortypes(p.proargtypes)),
                   p.provolatile = 'v',
                   n.nspname = 'pg_catalog' OR EXISTS (
                     SELECT 1 FROM pg_catalog.pg_depend d
                     WHERE d.classid = 'pg_catalog.pg_proc'::pg_catalog.regclass AND d.objid = p.oid AND d.deptype = 'e')
            FROM pg_catalog.pg_proc p
            JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
            CROSS JOIN exact
            WHERE p.prokind IN ('f', 'w')
              AND CASE WHEN exact.oid IS NOT NULL THEN p.oid = exact.oid
                  ELSE p.proname = {PostgreSqlText.Literal(name.Name)} AND {isInSchema}
                    AND {parameters.Count} >= p.pronargs - p.pronargdefaults
                    AND ({parameters.Count} <= p.pronargs OR p.provariadic <> 0) END
            ORDER BY 1
            """;
    }
}
