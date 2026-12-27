namespace Goodb.Core.Persistence;

/// <summary>Whose the transaction of a session is, which decides what a transaction of Goodb is in it.</summary>
public enum TransactionOwner
{
    /// <summary>The session begins and ends its transactions.</summary>
    Session,

    /// <summary>
    /// The application began the transaction and ends it: the session sets savepoints in it, and never commits nor rolls
    /// it back.
    /// </summary>
    Caller,
}
