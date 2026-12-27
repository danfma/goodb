namespace Goodb.Abstractions.Querying;

/// <summary>
/// A prebuilt, parameterized SQL statement produced at build time (spec FR-013). Carries the SQL text
/// and an optional no-boxing parameter-binding callback.
/// </summary>
public sealed class PreparedStatement
{
    /// <summary>Creates a prepared statement.</summary>
    /// <param name="sql">The prebuilt SQL using positional placeholders (<c>$1</c>, <c>$2</c>, …).</param>
    /// <param name="bindParameters">Optional callback that binds parameter values without boxing.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sql"/> is <see langword="null"/>.</exception>
    public PreparedStatement(string sql, Action<IParameterWriter>? bindParameters = null)
    {
        Sql = sql ?? throw new ArgumentNullException(nameof(sql));
        BindParameters = bindParameters;
    }

    /// <summary>The prebuilt SQL text.</summary>
    public string Sql { get; }

    /// <summary>Optional no-boxing parameter binder, or <see langword="null"/> when there are no parameters.</summary>
    public Action<IParameterWriter>? BindParameters { get; }

    /// <summary>
    /// Whether the statement may take longer than a driver waits by default, as a change of the schema of a large table:
    /// then only a limit that the connection string names, or the cancellation token, ends it. A provider whose driver
    /// limits no statement, as that of SQLite, has nothing to do for it.
    /// </summary>
    public bool MayTakeLong { get; init; }

    /// <summary>
    /// The tables with a policy that the statement reads or writes (041). A session refuses the statement before it
    /// is sent when it cannot hold those policies.
    /// </summary>
    public IReadOnlyList<PolicedTable> PolicedTables { get; init; } = [];

    /// <summary>
    /// Whether the statement locks the rows that it reads until the transaction ends (059). A session refuses it
    /// outside a transaction, where the lock would end with the statement.
    /// </summary>
    public bool LocksRows { get; init; }
}
