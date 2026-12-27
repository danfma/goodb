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
    /// The commands that the statement runs on those of <see cref="PolicedTables"/> that have a policy of one command
    /// (069). A table that is not listed is taken to have every command run on it.
    /// </summary>
    public IReadOnlyList<TableCommands> PolicedCommands { get; init; } = [];

    /// <summary>
    /// Those of <see cref="PolicedTables"/> whose values the session that sends the statement does not hold, and
    /// which the role of the connection may reach without them (065). A provider whose database holds policies has to
    /// refuse the statement there for any other role.
    /// </summary>
    public IReadOnlyList<TableLeftToRole> TablesLeftToRole { get; init; } = [];

    /// <summary>
    /// Whether the statement locks the rows that it reads until the transaction ends (059). A session refuses it
    /// outside a transaction, where the lock would end with the statement.
    /// </summary>
    public bool LocksRows { get; init; }

    /// <summary>
    /// Whether the statement belongs to a unit that reads <c>session::x</c>. A session over a connection of the
    /// application compares its values before it, as before a statement over a table with a policy (067).
    /// </summary>
    public bool UnitReadsSessionValues { get; init; }

    /// <summary>
    /// Whether what the statement does depends on the session values: a session that did not send them itself has to
    /// compare them with those of the database before it (067).
    /// </summary>
    public bool DependsOnSessionValues => UnitReadsSessionValues || PolicedTables.Count > 0;

    /// <summary>
    /// The commands that the statement runs on a table of <see cref="PolicedTables"/>: every one where it names none.
    /// </summary>
    /// <param name="table">The table.</param>
    public PolicyCommands CommandsOn(PolicedTable table)
    {
        var said = PolicyCommands.None;

        for (var i = 0; i < PolicedCommands.Count; i++)
        {
            if (ReferenceEquals(PolicedCommands[i].Table, table))
            {
                said |= PolicedCommands[i].Commands;
            }
        }

        // What is not known to be a command is not left out: the statement would run without a question.
        return said is PolicyCommands.None || (said & ~PolicyCommands.All) != 0
            ? PolicyCommands.All
            : said;
    }

    /// <summary>The statement with what the role of the connection has to be asked for (065).</summary>
    /// <param name="tables">The tables of <see cref="TablesLeftToRole"/>.</param>
    public PreparedStatement LeavingToRole(IReadOnlyList<TableLeftToRole> tables) =>
        Copy(BindParameters, tables);

    /// <summary>The statement with another binder of its parameters, and all else as it is.</summary>
    /// <param name="bindParameters">The binder.</param>
    public PreparedStatement BindingWith(Action<IParameterWriter>? bindParameters) =>
        Copy(bindParameters, TablesLeftToRole);

    // The one copy, so that nothing a statement carries is lost on the way to the provider.
    private PreparedStatement Copy(
        Action<IParameterWriter>? bindParameters,
        IReadOnlyList<TableLeftToRole> left
    ) =>
        new(Sql, bindParameters)
        {
            MayTakeLong = MayTakeLong,
            PolicedTables = PolicedTables,
            PolicedCommands = PolicedCommands,
            TablesLeftToRole = left,
            LocksRows = LocksRows,
            UnitReadsSessionValues = UnitReadsSessionValues,
        };
}
