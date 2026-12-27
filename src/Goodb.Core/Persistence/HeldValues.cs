using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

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
    /// Refuses the tables whose policy the session cannot hold, before anything is sent. Returns those that a role of
    /// its own may reach without the values, which the database has to judge (065).
    /// </summary>
    public IReadOnlyList<TableLeftToRole> Admit(
        IReadOnlyList<PolicedTable> tables,
        bool holdsPolicies
    )
    {
        ArgumentNullException.ThrowIfNull(tables);

        return tables.Count == 0
            ? []
            : [.. tables.Select(x => LeftToRoleOf(x, holdsPolicies)).OfType<TableLeftToRole>()];
    }

    // Null for a table whose values the session holds.
    private TableLeftToRole? LeftToRoleOf(PolicedTable table, bool holdsPolicies)
    {
        if (table.HoldsEverywhere && !holdsPolicies)
        {
            throw new NotSupportedException(
                $"'{table.Entity}' has a '@policy', which this database cannot hold. Write '@postgres::policy' "
                    + "to run it here without the isolation."
            );
        }

        if (_records.Any(x => x.GetType() == table.Values))
        {
            return null;
        }

        var refusal =
            $"'{table.Entity}' has a policy, and the session holds no {table.Values.Name}: "
            + HowToGive(table.Values);

        return holdsPolicies && table.RolesWithoutValues.Any()
            ? new TableLeftToRole(table, refusal)
            : throw new InvalidOperationException(refusal);
    }

    private string HowToGive(Type values)
    {
        var record = $"new {values.Name} {{ … }}";
        var opening = $"OpenSessionAsync({record}).";

        if (!_overCallersConnection)
        {
            return "open it with " + opening;
        }

        var held = _records.Count == 0 ? "holds no session values" : "was not given those";

        return $"a session over your own connection {held}. Give them to "
            + $"CreateSession(connection, transaction, {record}), or use one of the factory, opened with {opening}";
    }
}
