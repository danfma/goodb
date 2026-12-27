using Goodb.Abstractions.Querying;

namespace Goodb.Abstractions.Providers;

/// <summary>
/// A statement as a session admitted it, which is what <see cref="IDbSession"/> takes: what the build produced, and
/// what the database still has to judge of it before it runs.
/// </summary>
public readonly struct AdmittedStatement
{
    private readonly PreparedStatement? _prepared;
    private readonly IReadOnlyList<TableLeftToRole>? _left;

    /// <summary>A statement of which the database has nothing to judge: one over no table with a policy.</summary>
    /// <param name="prepared">The statement.</param>
    /// <exception cref="ArgumentException">
    /// The statement is over a table with a policy: say what is left to the role, if anything, with the other
    /// constructor.
    /// </exception>
    public AdmittedStatement(PreparedStatement prepared)
        : this(prepared, [])
    {
        if (prepared.PolicedTables.Count > 0)
        {
            throw new ArgumentException(
                "The statement is over a table with a policy, which no session has judged. An application runs it "
                    + "through an ISession.",
                nameof(prepared)
            );
        }
    }

    /// <summary>A statement with what the role of the connection has to be asked for (065).</summary>
    /// <param name="prepared">The statement.</param>
    /// <param name="tablesLeftToRole">The tables of <see cref="TablesLeftToRole"/>.</param>
    public AdmittedStatement(
        PreparedStatement prepared,
        IReadOnlyList<TableLeftToRole> tablesLeftToRole
    )
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(tablesLeftToRole);

        _prepared = prepared;
        _left = tablesLeftToRole;
    }

    /// <summary>The statement to run.</summary>
    /// <exception cref="InvalidOperationException">This is the default of the struct, which holds none.</exception>
    public PreparedStatement Prepared =>
        _prepared ?? throw new InvalidOperationException("No statement was admitted.");

    /// <summary>
    /// Those of <see cref="PreparedStatement.PolicedTables"/> whose values the session that sends the statement does
    /// not hold, and which the role of the connection may reach without them (065). A provider whose database holds
    /// policies has to refuse the statement there for any other role. None is said of a statement whose values the session
    /// holds, and of one that a caller of <see cref="IDbSession"/> did not judge: a provider that sent no values takes
    /// every table of <see cref="PreparedStatement.PolicedTables"/> then as left to the role.
    /// </summary>
    public IReadOnlyList<TableLeftToRole> TablesLeftToRole => _left ?? [];

    /// <summary>
    /// Whether what the statement does depends on the session values: a session that did not send them itself has to
    /// compare them with those of the database before it (067).
    /// </summary>
    public bool DependsOnSessionValues =>
        Prepared.UnitReadsSessionValues || Prepared.PolicedTables.Count > 0;
}
