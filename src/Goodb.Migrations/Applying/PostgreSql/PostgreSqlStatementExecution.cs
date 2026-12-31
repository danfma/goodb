using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <inheritdoc cref="IStatementExecution"/>
internal sealed class PostgreSqlStatementExecution(bool disableRowSecurity = false)
    : IStatementExecution
{
    public const string ReadStringsAsStandard = "standard_conforming_strings = on";

    public const string DisableRowSecurity = "row_security = off";

    private const string InsufficientPrivilege = "42501";

    private const string RowSecuritySourceFile = "rls.c";

    private const string RowSecuritySourceRoutine = "check_enable_rls";

    private bool _forTransactionOnly = true;

    public async ValueTask PrepareSessionAsync(
        IDbSession session,
        bool forTransactionOnly,
        CancellationToken cancellationToken
    )
    {
        _forTransactionOnly = forTransactionOnly;
        var set = forTransactionOnly ? "SET LOCAL " : "SET ";

        await session
            .ExecuteAsync(
                new AdmittedStatement(new SqlStatement(set + ReadStringsAsStandard)),
                cancellationToken
            )
            .ConfigureAwait(false);

        if (disableRowSecurity)
        {
            await session
                .ExecuteAsync(
                    new AdmittedStatement(new SqlStatement(set + DisableRowSecurity)),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }

    public async ValueTask<Execution> ExecuteAsync(
        IDbSession session,
        ChangeSql statement,
        CancellationToken cancellationToken
    )
    {
        // A block before it may have set how a string literal is read, and a data statement holds some.
        if (statement is DataSql)
        {
            await session
                .ExecuteAsync(
                    new AdmittedStatement(new SqlStatement("SET LOCAL " + ReadStringsAsStandard)),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        var rows = await session
            .ExecuteAsync(
                new AdmittedStatement(PostgreSqlVerbatimStatement.Of(statement.Sql)),
                cancellationToken
            )
            .ConfigureAwait(false);

        // A sql block may have turned row_security back on for itself; restore row_security = off at the end of the
        // block, before the next change.
        if (statement.EndsSqlBlock && disableRowSecurity)
        {
            var set = _forTransactionOnly ? "SET LOCAL " : "SET ";

            await session
                .ExecuteAsync(
                    new AdmittedStatement(new SqlStatement(set + DisableRowSecurity)),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        return statement is DataSql ? new Execution(Rows: rows) : new Execution();
    }

    /// <summary>
    /// No answer of the server, or one that says the connection ends (08, 57P): what was sent may have been done.
    /// 08P01 is among them, which a proxy says of a server it lost.
    /// </summary>
    public bool IsUnanswered(DbException failure) =>
        failure.SqlState is not { } state
        || state.StartsWith("08", StringComparison.Ordinal)
        || state.StartsWith("57P", StringComparison.Ordinal);

    public bool IsNameTaken(DbException failure) => failure.SqlState == "42P07";

    // The server refuses a '$1' that is given no value with 08P01, which does not name it, and which of a
    // connection says that nobody knows.
    public string? MissingValueNote(ChangeSql statement) =>
        statement.IsAsWritten && SqlBlockScanner.RefersToACallerParameter(statement.Sql)
            ? "Note: a sql block is given no value for '$1', or for any such number."
            : null;

    public string? FailureNote(ChangeSql statement, DbException failure)
    {
        if (!disableRowSecurity || !IsRowSecurityRefusal(failure))
        {
            return null;
        }

        return statement.IsAsWritten
            ? "Note: this migration runs with row_security = off. A sql block has to lift and restore "
                + "FORCE ROW LEVEL SECURITY by itself, or set row_security = on where a policy admits "
                + "the migrating role (or run migrations as the table owner or a role with BYPASSRLS)."
            : "Note: this migration runs with row_security = off. Declare force: true in the policy if "
                + "the table has FORCE ROW LEVEL SECURITY that the schema does not declare, or run "
                + "migrations as the table owner or a role with BYPASSRLS.";
    }

    public MigrationRefusal? RefusalOf(ChangeSql statement, DbException failure) =>
        statement is RefuseRowSecuritySql
            ? RowSecurityRefusalOf(failure)
            : ExtensionRefusalOf(statement, failure);

    // Another failure of that statement, as one of the connection, is told as any.
    private static MigrationRefusal? RowSecurityRefusalOf(DbException failure)
    {
        const string start = RowSecurityUnderView.Code + ": ";
        var at = failure.Message.IndexOf(start, StringComparison.Ordinal);

        return at < 0
            ? null
            : MigrationRefusal.Of(
                DiagnosticDescriptors.RowSecurityUnderMaterializedView,
                failure.Message[(at + start.Length)..]
            );
    }

    private static MigrationRefusal? ExtensionRefusalOf(ChangeSql statement, DbException failure) =>
        statement is ExtensionChangeSql { Need: var need }
        && ExtensionProblem.OfFailure(
            need,
            failure.SqlState,
            failure.Message,
            ExtensionRefusals.Again
        )
            is { } problem
            ? ExtensionRefusals.Of(problem)
            : null;

    // PostgreSQL reports both row-security refusals and missing GRANTs with 42501; the server's error source
    // (rls.c / check_enable_rls, exposed in PostgresException.Data) separates them regardless of lc_messages.
    private static bool IsRowSecurityRefusal(DbException failure) =>
        failure.SqlState == InsufficientPrivilege
        && (
            string.Equals(
                failure.Data["File"] as string,
                RowSecuritySourceFile,
                StringComparison.Ordinal
            )
            || string.Equals(
                failure.Data["Routine"] as string,
                RowSecuritySourceRoutine,
                StringComparison.Ordinal
            )
        );
}
