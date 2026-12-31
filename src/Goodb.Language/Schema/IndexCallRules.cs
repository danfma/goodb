using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What is wrong with the calls of the indexes of an entity (101). It is asked once the functions of the project are
/// known, which another file may declare.
/// </summary>
internal static class IndexCallRules
{
    /// <summary><c>ORM508</c> for each call that the rules refuse.</summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        DeclaredFunctions functions,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        foreach (var index in entity.Indexes)
        {
            foreach (var member in index.Members)
            {
                if (ProblemOf(entity, index, member, functions, convention, database) is { } why)
                {
                    yield return IndexRules.Unusable(entity, member, why);
                }
            }
        }
    }

    /// <summary>Why the member calls a function as the index cannot, or null.</summary>
    public static string? ProblemOf(
        EntityModel entity,
        IndexModel index,
        IndexMember member,
        DeclaredFunctions functions,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        if (member.Call is not { } call)
        {
            return null;
        }

        var held = IndexCall.Of(entity, call, functions, convention);

        return held.Expression is { } expression
            ? expression.Sql is DatabaseCallExpr { Function: var function }
                ? ProblemOfDatabases(function, index, database)
                : null
            : held.Problem;
    }

    private static string? ProblemOfDatabases(
        DatabaseFunction function,
        IndexModel index,
        TargetDatabase database
    )
    {
        var isOnPostgreSql = !database.IsSqliteAlone();
        var isOnSqlite = !index.IsPostgreSqlOnly && !database.IsPostgreSqlAlone();

        if (isOnPostgreSql && function.NameIn(DatabaseName.PostgreSql) is null)
        {
            return Nameless(function, "PostgreSQL");
        }

        if (isOnSqlite && function.NameIn(DatabaseName.Sqlite) is null)
        {
            return Nameless(function, "SQLite") + ", or write 'postgres::index(…)'";
        }

        if (isOnPostgreSql && function.ResultType == "JsonText")
        {
            return $"'{function.Name}' gives a JsonText, which PostgreSQL cannot order or compare";
        }

        return isOnSqlite && index.IsUnique && function.ResultType == "Decimal"
            ? $"'{function.Name}' gives a Decimal, and SQLite would take 1.0 and 1.00 for two values of a unique index"
            : null;
    }

    private static string Nameless(DatabaseFunction function, string database) =>
        $"'{function.Name}' has no name on {database}, where the index is made too; give it one in its declaration";
}
