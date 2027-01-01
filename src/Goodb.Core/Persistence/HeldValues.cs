using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Policies;

namespace Goodb.Core.Persistence;

/// <summary>The session values of a session (041), and what it refuses without them.</summary>
internal sealed class HeldValues
{
    private readonly IReadOnlyList<ISessionValues> _records;
    private readonly bool _overCallersConnection;

    private HeldValues(
        IReadOnlyList<ISessionValues> records,
        IReadOnlyList<SessionSetting> settings,
        bool overCallersConnection = false
    )
    {
        _records = records;
        _overCallersConnection = overCallersConnection;
        Settings = settings;
    }

    public static HeldValues None { get; } = new([], []);

    // One for all: such a session is made for each request.
    private static HeldValues NoneOverCallersConnection { get; } =
        new([], [], overCallersConnection: true);

    /// <summary>Each value as a setting of the database.</summary>
    public IReadOnlyList<SessionSetting> Settings { get; }

    /// <summary>Takes the values as they are now; a value that the database would read as none is refused.</summary>
    public static HeldValues Of(IReadOnlyList<ISessionValues> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        foreach (var record in records)
        {
            ArgumentNullException.ThrowIfNull(record, nameof(records));
        }

        if (records.Select(x => x.GetType()).Distinct().Count() != records.Count)
        {
            throw new ArgumentException(
                "A session takes one record of values for each module.",
                nameof(records)
            );
        }

        var kept = records.ToArray();
        var settings = kept.SelectMany(x => x.Settings).ToArray();

        // 'default' passed no factory, and names no setting.
        if (settings.Contains(default))
        {
            throw new ArgumentException(
                "A record holds a setting without a name.",
                nameof(records)
            );
        }

        // Two modules can read one setting; the value set last would win for the tables of both.
        var isAmbiguous = settings
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Any(x => x.Select(y => y.Value).Distinct(StringComparer.Ordinal).Count() > 1);

        if (isAmbiguous)
        {
            throw new ArgumentException(
                "Two records give one setting of the database different values.",
                nameof(records)
            );
        }

        // Sent once, however many modules read it.
        return new HeldValues(
            kept,
            [.. settings.DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase)]
        );
    }

    /// <summary>
    /// Those of a session over a connection of the application (051). Its settings are never sent: one sent in the
    /// transaction of the application would stay there for what the application sends after it. The application applies
    /// them, and the provider compares (067).
    /// </summary>
    public static HeldValues OverCallersConnection(IReadOnlyList<ISessionValues> records)
    {
        if (records is { Count: 0 })
        {
            return NoneOverCallersConnection;
        }

        var held = Of(records);

        return new HeldValues(held._records, held.Settings, overCallersConnection: true);
    }

    public TValues RecordOf<TValues>()
        where TValues : class, ISessionValues =>
        _records.OfType<TValues>().FirstOrDefault()
        ?? throw new InvalidOperationException(
            $"The session holds no {typeof(TValues).Name}: {HowToGive(typeof(TValues))}"
        );

    /// <summary>
    /// Refuses the tables whose policy the session cannot hold, before anything is sent: those that no role may reach
    /// without the values. Which commands run is not known here; each statement is admitted again with its own.
    /// </summary>
    public void Require(IReadOnlyList<PolicedTable> tables, bool holdsPolicies)
    {
        ArgumentNullException.ThrowIfNull(tables);

        foreach (var table in tables)
        {
            RefuseWhereNothingIsolates(table, holdsPolicies);

            if (IsHeld(table))
            {
                continue;
            }

            if (!holdsPolicies || table.RolePolicies.All(x => x.ReadsValues))
            {
                throw new InvalidOperationException(RefusalOf(table, PolicyCommands.All));
            }
        }
    }

    /// <summary>
    /// Refuses the statement where the session cannot hold the policies of its tables, before it is sent. Returns what
    /// a role of its own may run without the values, which the database has to judge (065).
    /// </summary>
    public IReadOnlyList<TableLeftToRole> Admit(SqlStatement statement, bool holdsPolicies) =>
        statement.PolicedTables.Count == 0
            ? []
            :
            [
                .. statement.PolicedTables.SelectMany(x =>
                    LeftToRoleOf(x, statement.CommandsOn(x), holdsPolicies)
                ),
            ];

    private static void RefuseWhereNothingIsolates(PolicedTable table, bool holdsPolicies)
    {
        if (table.HoldsEverywhere && !holdsPolicies)
        {
            throw new NotSupportedException(
                $"'{table.Entity}' has a 'policy', which this database cannot hold. Write 'postgres::policy' "
                    + "to run it here without the isolation."
            );
        }
    }

    // Of every module whose values the policies read: the setting of one that is not held would be read as none.
    private bool IsHeld(PolicedTable table) =>
        IsHeld(table.Values) && table.OtherValues.All(IsHeld);

    private bool IsHeld(Type values) => _records.Any(x => x.GetType() == values);

    // Nothing for a table whose values the session holds.
    private IEnumerable<TableLeftToRole> LeftToRoleOf(
        PolicedTable table,
        PolicyCommands commands,
        bool holdsPolicies
    )
    {
        RefuseWhereNothingIsolates(table, holdsPolicies);

        if (IsHeld(table))
        {
            return [];
        }

        return [.. table.AskedFor(commands).Select(x => LeftToRoleFor(table, x, holdsPolicies))];
    }

    // Without roles no command of its own would let the session through, so none is named.
    private TableLeftToRole LeftToRoleFor(
        PolicedTable table,
        PolicyCommands command,
        bool holdsPolicies
    ) =>
        RoleAdmission.LeftToRole(
            table,
            command,
            RefusalOf(table, holdsPolicies ? command : PolicyCommands.All),
            holdsPolicies
        );

    private string RefusalOf(PolicedTable table, PolicyCommands command)
    {
        var needed = ValuesOf(table);
        var missing = string.Join(" and no ", needed.Where(x => !IsHeld(x)).Select(x => x.Name));

        return $"'{table.Entity}' has a policy, and the session holds no {missing}"
            + $"{RoleAdmission.Needing(command)}: {HowToGive(needed)}";
    }

    private string HowToGive(params Type[] values)
    {
        var records = string.Join(", ", values.Select(x => $"new {x.Name} {{ … }}"));
        var record = values.Length == 1 ? records : $"[{records}]";
        var opening = $"OpenSessionAsync({record}).";

        if (!_overCallersConnection)
        {
            return "open it with " + opening;
        }

        var held = _records.Count == 0 ? "holds no session values" : "was not given those";

        return $"a session over your own connection {held}. Give them to "
            + $"CreateSession(connection, transaction, {record}), or use one of the factory, opened with {opening}";
    }

    private static Type[] ValuesOf(PolicedTable table) => [table.Values, .. table.OtherValues];
}
