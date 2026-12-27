using System;
using Microsoft.Extensions.Logging;

namespace Goodb.Core.Persistence.Logging;

/// <summary>The entries of the log of the SQL: their levels, texts and properties.</summary>
internal static partial class SqlLogMessages
{
    private const string Statement =
        " in {ElapsedMilliseconds} ms. Rows: {Rows}. Parameters: [{Parameters}]\n{Sql}";

    [LoggerMessage(
        EventId = SqlLogEvents.StatementExecuted,
        EventName = SqlLogEvents.StatementExecutedName,
        Level = LogLevel.Debug,
        Message = "Executed a statement" + Statement,
        SkipEnabledCheck = true
    )]
    public static partial void StatementExecuted(
        ILogger logger,
        double elapsedMilliseconds,
        int rows,
        string parameters,
        string sql
    );

    [LoggerMessage(
        EventId = SqlLogEvents.StatementStopped,
        EventName = SqlLogEvents.StatementStoppedName,
        Level = LogLevel.Debug,
        Message = "Stopped reading the rows of a statement" + Statement,
        SkipEnabledCheck = true
    )]
    public static partial void StatementStopped(
        ILogger logger,
        double elapsedMilliseconds,
        int rows,
        string parameters,
        string sql
    );

    [LoggerMessage(
        EventId = SqlLogEvents.StatementFailed,
        EventName = SqlLogEvents.StatementFailedName,
        Level = LogLevel.Error,
        Message = "A statement failed" + Statement,
        SkipEnabledCheck = true
    )]
    public static partial void StatementFailed(
        ILogger logger,
        Exception exception,
        double elapsedMilliseconds,
        int rows,
        string parameters,
        string sql
    );

    [LoggerMessage(
        EventId = SqlLogEvents.StatementCancelled,
        EventName = SqlLogEvents.StatementCancelledName,
        Level = LogLevel.Debug,
        Message = "Cancelled a statement" + Statement,
        SkipEnabledCheck = true
    )]
    public static partial void StatementCancelled(
        ILogger logger,
        double elapsedMilliseconds,
        int rows,
        string parameters,
        string sql
    );

    [LoggerMessage(
        EventId = SqlLogEvents.TransactionBegun,
        EventName = SqlLogEvents.TransactionBegunName,
        Level = LogLevel.Debug,
        Message = "Began a transaction in {ElapsedMilliseconds} ms"
    )]
    public static partial void TransactionBegun(ILogger logger, double elapsedMilliseconds);

    [LoggerMessage(
        EventId = SqlLogEvents.TransactionCommitted,
        EventName = SqlLogEvents.TransactionCommittedName,
        Level = LogLevel.Debug,
        Message = "Committed a transaction in {ElapsedMilliseconds} ms"
    )]
    public static partial void TransactionCommitted(ILogger logger, double elapsedMilliseconds);

    [LoggerMessage(
        EventId = SqlLogEvents.TransactionRolledBack,
        EventName = SqlLogEvents.TransactionRolledBackName,
        Level = LogLevel.Debug,
        Message = "Rolled back a transaction in {ElapsedMilliseconds} ms"
    )]
    public static partial void TransactionRolledBack(ILogger logger, double elapsedMilliseconds);

    [LoggerMessage(
        EventId = SqlLogEvents.SavepointSet,
        EventName = SqlLogEvents.SavepointSetName,
        Level = LogLevel.Debug,
        Message = "Set a savepoint in {ElapsedMilliseconds} ms"
    )]
    public static partial void SavepointSet(ILogger logger, double elapsedMilliseconds);

    [LoggerMessage(
        EventId = SqlLogEvents.SavepointReleased,
        EventName = SqlLogEvents.SavepointReleasedName,
        Level = LogLevel.Debug,
        Message = "Released a savepoint in {ElapsedMilliseconds} ms"
    )]
    public static partial void SavepointReleased(ILogger logger, double elapsedMilliseconds);

    [LoggerMessage(
        EventId = SqlLogEvents.SavepointRolledBack,
        EventName = SqlLogEvents.SavepointRolledBackName,
        Level = LogLevel.Debug,
        Message = "Rolled back to a savepoint in {ElapsedMilliseconds} ms"
    )]
    public static partial void SavepointRolledBack(ILogger logger, double elapsedMilliseconds);

    [LoggerMessage(
        EventId = SqlLogEvents.SchemaLocked,
        EventName = SqlLogEvents.SchemaLockedName,
        Level = LogLevel.Debug,
        Message = "Waited {ElapsedMilliseconds} ms for the schema lock"
    )]
    public static partial void SchemaLocked(ILogger logger, double elapsedMilliseconds);

    [LoggerMessage(
        EventId = SqlLogEvents.TransactionFailed,
        EventName = SqlLogEvents.TransactionFailedName,
        Level = LogLevel.Error,
        Message = "The {Operation} of a transaction failed after {ElapsedMilliseconds} ms"
    )]
    public static partial void TransactionFailed(
        ILogger logger,
        Exception exception,
        string operation,
        double elapsedMilliseconds
    );

    [LoggerMessage(
        EventId = SqlLogEvents.TransactionCancelled,
        EventName = SqlLogEvents.TransactionCancelledName,
        Level = LogLevel.Debug,
        Message = "Cancelled the {Operation} of a transaction after {ElapsedMilliseconds} ms"
    )]
    public static partial void TransactionCancelled(
        ILogger logger,
        string operation,
        double elapsedMilliseconds
    );

    [LoggerMessage(
        EventId = SqlLogEvents.ConnectionFailed,
        EventName = SqlLogEvents.ConnectionFailedName,
        Level = LogLevel.Error,
        Message = "A connection failed to open after {ElapsedMilliseconds} ms"
    )]
    public static partial void ConnectionFailed(
        ILogger logger,
        Exception exception,
        double elapsedMilliseconds
    );

    [LoggerMessage(
        EventId = SqlLogEvents.ConnectionCancelled,
        EventName = SqlLogEvents.ConnectionCancelledName,
        Level = LogLevel.Debug,
        Message = "Cancelled the opening of a connection after {ElapsedMilliseconds} ms"
    )]
    public static partial void ConnectionCancelled(ILogger logger, double elapsedMilliseconds);
}
