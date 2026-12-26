using System.Data.Common;

namespace Goodb.Abstractions.Sessions;

/// <summary>
/// Thrown by a commit whose connection had already fallen: the commit was not sent, and nothing of the transaction was
/// kept. The whole unit of work can run again, on another session.
/// </summary>
public sealed class LostTransactionException : DbException
{
    private const string Explanation =
        "The transaction was lost with its connection, and nothing of it was committed. Run the whole unit of work "
        + "again, on another session.";

    /// <summary>Initializes a new instance.</summary>
    public LostTransactionException()
        : base(Explanation) { }

    /// <summary>Always true: running the unit of work again repeats nothing that was kept.</summary>
    public override bool IsTransient => true;

    /// <summary>
    /// <c>40000</c>, the class of a transaction that was rolled back. Without a state, or with one of a connection, the
    /// answer of a commit would be taken for lost, and this one is known.
    /// </summary>
    public override string SqlState => "40000";
}
