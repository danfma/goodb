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

    /// <summary>Runs a statement as it is written.</summary>
    ValueTask ExecuteAsync(
        IDbSession session,
        ChangeSql statement,
        CancellationToken cancellationToken
    );

    /// <summary>Whether what was sent may have been done although the failure does not say.</summary>
    bool IsUnanswered(DbException failure);

    /// <summary>What to say of a statement that asks for a value which nothing gives it, or null.</summary>
    string? MissingValueNote(ChangeSql statement);
}
