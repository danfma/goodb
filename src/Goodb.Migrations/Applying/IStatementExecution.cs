using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Changes;

namespace Goodb.Migrations.Applying;

/// <summary>How the statements of a migration run on a database, and what its failures mean.</summary>
internal interface IStatementExecution
{
    /// <summary>
    /// Makes the database read the string literals of the statements as the standard of SQL does, which is how they
    /// are written.
    /// </summary>
    ValueTask ReadStringsAsStandardAsync(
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
