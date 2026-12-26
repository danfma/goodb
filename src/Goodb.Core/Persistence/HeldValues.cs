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

    private HeldValues(
        IReadOnlyList<ISessionValues> records,
        IReadOnlyList<SessionSetting> settings
    )
    {
        _records = records;
        Settings = settings;
    }

    public static HeldValues None { get; } = new([], []);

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

    public TValues RecordOf<TValues>()
        where TValues : class, ISessionValues =>
        _records.OfType<TValues>().FirstOrDefault()
        ?? throw new InvalidOperationException(
            $"The session holds no {typeof(TValues).Name}: open it with OpenSessionAsync(new {typeof(TValues).Name} "
                + "{ … })."
        );

    /// <summary>Refuses the tables whose policy the session cannot hold, before anything is sent.</summary>
    public void Require(IReadOnlyList<PolicedTable> tables, bool holdsPolicies)
    {
        ArgumentNullException.ThrowIfNull(tables);

        foreach (var table in tables)
        {
            if (table.HoldsEverywhere && !holdsPolicies)
            {
                throw new NotSupportedException(
                    $"'{table.Entity}' has a '@policy', which this database cannot hold. Write '@postgres::policy' "
                        + "to run it here without the isolation."
                );
            }

            if (!_records.Any(x => x.GetType() == table.Values))
            {
                throw new InvalidOperationException(
                    $"'{table.Entity}' has a policy, and the session holds no {table.Values.Name}: open it with "
                        + $"OpenSessionAsync(new {table.Values.Name} {{ … }})."
                );
            }
        }
    }
}
