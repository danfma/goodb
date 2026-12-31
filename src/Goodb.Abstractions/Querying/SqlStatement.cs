using Goodb.Abstractions.Sessions;

namespace Goodb.Abstractions.Querying;

/// <summary>
/// A prebuilt, parameterized SQL statement produced at build time (spec FR-013). Carries the SQL text
/// and an optional no-boxing parameter-binding callback.
/// </summary>
public sealed class SqlStatement
{
    /// <summary>Creates a statement.</summary>
    /// <param name="sql">The prebuilt SQL using positional placeholders (<c>$1</c>, <c>$2</c>, …).</param>
    /// <param name="bindParameters">Optional callback that binds parameter values without boxing.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sql"/> is <see langword="null"/>.</exception>
    public SqlStatement(string sql, Action<IParameterWriter>? bindParameters = null)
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
    /// The views that the statement reads tables with a policy through, as the database names them: those that it names
    /// and those that they read (099). PostgreSQL holds the policies there only for a view with
    /// <c>security_invoker</c>, so a session refuses the statement when one is without it.
    /// </summary>
    public IReadOnlyList<string> PolicedViews { get; init; } = [];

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
    /// Creates the <see cref="DuplicateKeyInListException"/> for a database cardinality failure (<c>21000</c>) when
    /// this statement is a list upsert for which that failure can mean nothing else; <see langword="null"/> for every
    /// other statement.
    /// </summary>
    public Func<Exception, DuplicateKeyInListException>? DuplicateKeyInList { get; init; }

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

        return said == PolicyCommands.None ? PolicyCommands.All : said;
    }

    /// <summary>The statement with another binder of its parameters, and all else as it is.</summary>
    /// <param name="bindParameters">The binder.</param>
    internal SqlStatement BindingWith(Action<IParameterWriter>? bindParameters) =>
        // The one copy, so that nothing a statement carries is lost on the way to the provider.
        new(Sql, bindParameters)
        {
            MayTakeLong = MayTakeLong,
            PolicedTables = PolicedTables,
            PolicedCommands = PolicedCommands,
            PolicedViews = PolicedViews,
            LocksRows = LocksRows,
            UnitReadsSessionValues = UnitReadsSessionValues,
            DuplicateKeyInList = DuplicateKeyInList,
        };
}
