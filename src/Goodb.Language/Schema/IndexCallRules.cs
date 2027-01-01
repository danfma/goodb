using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What is wrong with the calls of the indexes of an entity (101). It is asked once the functions of the project are
/// known, which another file may declare.
/// </summary>
internal static class IndexCallRules
{
    private const string ComputedInAQuery =
        "SQLite computes a part of it in a query of its own, as the comparison of a Decimal or 'ends_with'";

    private const string JsonTextHasNoOrder = "PostgreSQL cannot order or compare a JsonText";

    /// <summary><c>ORM508</c> for each call that the rules refuse.</summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        DeclaredFunctions functions,
        ReferenceTargets targets,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        foreach (var index in entity.Indexes)
        {
            foreach (var member in index.Include.Where(x => x.Computed is not null))
            {
                if (member.Computed!.IsOfKeptMember)
                {
                    continue;
                }

                yield return member.Computed.IsOfNoMember
                    ? UnknownMember(entity, member)
                    : IndexRules.Unusable(
                        entity,
                        member,
                        "it is computed, and 'include:' keeps the columns of members; '@stored' makes it one"
                    );
            }

            foreach (var member in index.Members)
            {
                if (member.Computed is { IsOfNoMember: true })
                {
                    yield return UnknownMember(entity, member);
                }
                else if (
                    ProblemOf(entity, index, member, functions, targets, convention, database) is
                    { } why
                )
                {
                    yield return IndexRules.Unusable(entity, member, why);
                }
            }

            foreach (var why in ComputedKeyRules.Problems(entity, index, targets, convention))
            {
                yield return why;
            }
        }
    }

    /// <summary>Why the index cannot be over what the member calls or computes, or null.</summary>
    public static string? ProblemOf(
        EntityModel entity,
        IndexModel index,
        IndexMember member,
        DeclaredFunctions functions,
        ReferenceTargets targets,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        if (member.Computed is { IsOfKeptMember: true })
        {
            return
                entity.KeptMember(member.Name) is { DslType: "JsonText" }
                && !database.IsSqliteAlone()
                ? JsonTextHasNoOrder
                : null;
        }

        if (member.Computed is { } computed)
        {
            return computed.Expression is { } computation
                ? ProblemOfComputation(
                    entity,
                    index,
                    computation,
                    EntityColumns.ConstraintMembers(entity.WithKeptColumns(), targets, convention),
                    functions,
                    convention,
                    database
                )
                : computed.Problem;
        }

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

    /// <summary>Why the index cannot be over the expression, which names <paramref name="members"/>, or null.</summary>
    public static string? ProblemOfComputation(
        EntityModel entity,
        IndexModel index,
        Expression computation,
        IReadOnlyList<PropertyModel> members,
        DeclaredFunctions functions,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var computed = IndexedExpression.Of(entity, computation, members, functions, convention);

        if (computed.Expression is not { } expression)
        {
            return computed.Problem;
        }

        if (computed.Type == GoodbType.JsonText && !database.IsSqliteAlone())
        {
            return JsonTextHasNoOrder;
        }

        if (IsOnSqlite(index, database) && SqliteRenderer.Instance.HoldsQuery(expression.Sql))
        {
            return ComputedInAQuery
                + ", and no index holds one; "
                + (
                    index.IsUnique
                        ? "store what it computes in a member"
                        : "write 'postgres::index(…)'"
                );
        }

        return CalledBy(expression.Sql)
            .Select(x => ProblemOfNames(x, index, database))
            .FirstOrDefault(x => x is not null);
    }

    /// <summary>
    /// Why a database of the project cannot keep what the expression gives in a column of the table (116), or null.
    /// </summary>
    public static string? ProblemOfColumn(
        EntityModel entity,
        Expression computation,
        IReadOnlyList<PropertyModel> members,
        DeclaredFunctions functions,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var computed = IndexedExpression.Of(
            entity,
            computation,
            members,
            functions,
            convention,
            RowValueHolder.Column
        );

        if (computed.Expression is not { } expression)
        {
            return computed.Problem;
        }

        if (!database.IsPostgreSqlAlone() && SqliteRenderer.Instance.HoldsQuery(expression.Sql))
        {
            return ComputedInAQuery + ", and no column of SQLite keeps one; leave '@stored' out";
        }

        // SQLite has one type of column for each type of the language, whatever '@postgres::column_type' says.
        var typeProblem = database.IsSqliteAlone()
            ? null
            : KeptColumnType.ProblemOf(expression.Sql, computed.Type);

        return typeProblem
            ?? CalledBy(expression.Sql)
                .Select(x => ProblemOfNames(x, database))
                .FirstOrDefault(x => x is not null);
    }

    private static List<DatabaseFunction> CalledBy(SqlExpr sql)
    {
        var called = new List<DatabaseFunction>();

        SqlInspect.Any(
            sql,
            x =>
            {
                if (x is DatabaseCallExpr call)
                {
                    called.Add(call.Function);
                }

                return false;
            }
        );

        return called;
    }

    // What one of the databases of the project could not make the column of, for the lack of the function.
    private static string? ProblemOfNames(DatabaseFunction function, TargetDatabase database)
    {
        var lacking =
            !database.IsSqliteAlone() && function.NameIn(DatabaseName.PostgreSql) is null
                ? "PostgreSQL"
            : !database.IsPostgreSqlAlone() && function.NameIn(DatabaseName.Sqlite) is null
                ? "SQLite"
            : null;

        return lacking is null
            ? null
            : $"'{function.Name}' has no name on {lacking}, where the column is made too; give it one in its declaration";
    }

    // What no database could make, for the lack of the function.
    private static string? ProblemOfNames(
        DatabaseFunction function,
        IndexModel index,
        TargetDatabase database
    )
    {
        if (!database.IsSqliteAlone() && function.NameIn(DatabaseName.PostgreSql) is null)
        {
            return Nameless(function, "PostgreSQL");
        }

        return IsOnSqlite(index, database) && function.NameIn(DatabaseName.Sqlite) is null
            ? Nameless(function, "SQLite") + ", or write 'postgres::index(…)'"
            : null;
    }

    private static bool IsOnSqlite(IndexModel index, TargetDatabase database) =>
        !index.IsPostgreSqlOnly && !database.IsPostgreSqlAlone();

    private static string? ProblemOfDatabases(
        DatabaseFunction function,
        IndexModel index,
        TargetDatabase database
    )
    {
        if (ProblemOfNames(function, index, database) is { } nameless)
        {
            return nameless;
        }

        if (!database.IsSqliteAlone() && function.ResultType == "JsonText")
        {
            return $"'{function.Name}' gives a JsonText, which PostgreSQL cannot order or compare";
        }

        return IsOnSqlite(index, database) && index.IsUnique && function.ResultType == "Decimal"
            ? $"'{function.Name}' gives a Decimal, and SQLite would take 1.0 and 1.00 for two values of a unique index"
            : null;
    }

    private static string Nameless(DatabaseFunction function, string database) =>
        $"'{function.Name}' has no name on {database}, where the index is made too; give it one in its declaration";

    private static DiagnosticInfo UnknownMember(EntityModel entity, IndexMember member) =>
        new(
            DiagnosticDescriptors.ConstraintUnknownMember,
            member.Location,
            new EquatableArray<string>([member.Name, entity.Name])
        );
}
