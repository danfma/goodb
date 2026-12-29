using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Changes;

namespace Goodb.Migrations.Applying;

/// <summary>How the statements of a migration run on a database, and what its failures mean.</summary>
internal interface IStatementExecution
{
    /// <summary>
    /// Sets the session so that the statements of a migration mean what they say, as that a string literal is read as
    /// the standard of SQL does.
    /// </summary>
    ValueTask PrepareSessionAsync(
        IDbSession session,
        bool forTransactionOnly,
        CancellationToken cancellationToken
    );

    /// <summary>What the session needs before the transaction of a migration begins.</summary>
    ValueTask BeforeTransactionAsync(IDbSession session, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    /// <summary>What is looked at before the transaction of a migration commits.</summary>
    /// <exception cref="StatementRefusedException">The migration is not to be committed.</exception>
    ValueTask BeforeCommitAsync(IDbSession session, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    /// <summary>Gives the session back what it had, however the transaction ended.</summary>
    ValueTask AfterTransactionAsync(IDbSession session) => ValueTask.CompletedTask;

    /// <summary>Runs a statement.</summary>
    /// <returns>What running it told.</returns>
    /// <exception cref="StatementRefusedException">The database holds what the statement must not meet.</exception>
    ValueTask<Execution> ExecuteAsync(
        IDbSession session,
        ChangeSql statement,
        CancellationToken cancellationToken
    );

    /// <summary>Whether what was sent may have been done although the failure does not say.</summary>
    bool IsUnanswered(DbException failure);

    /// <summary>Whether a statement failed because what it creates has a name that is held.</summary>
    bool IsNameTaken(DbException failure);

    /// <summary>What to say of a statement that asks for a value which nothing gives it, or null.</summary>
    string? MissingValueNote(ChangeSql statement);

    /// <summary>What to say of a failure of a statement that the database text alone does not explain, or null.</summary>
    string? FailureNote(ChangeSql statement, DbException failure) => null;

    /// <summary>
    /// The refusal of its own that a failure of a statement is, or null when it is told as any failure.
    /// </summary>
    MigrationRefusal? RefusalOf(ChangeSql statement, DbException failure) => null;
}

/// <summary>What running a statement told.</summary>
/// <param name="Rewritten">
/// The SQL that ran, when it is not the text of the statement; empty when the database asked for none, and null when it
/// is that text.
/// </param>
/// <param name="Rows">How many rows a data statement affected; null for any other statement.</param>
internal readonly record struct Execution(string? Rewritten = null, int? Rows = null);

/// <summary>The rows that a data statement of a migration affected.</summary>
internal sealed record AffectedRows(StatementSource Source, int Count);
