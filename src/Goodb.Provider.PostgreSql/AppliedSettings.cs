using System.Collections.Concurrent;
using Goodb.Abstractions.Sessions;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// The session values that the application applies to its own transaction (067). Goodb writes none of them: it reads them
/// and compares, each time, for the application may change one, or roll back a savepoint that restores the former one,
/// between two calls. They are compared in the batch of the statement, and read alone only to say what is wrong. No
/// message holds a value.
/// </summary>
internal sealed class AppliedSettings
{
    private const string Marker = "goodb:setting:";

    // By the number of settings: a session over a connection lives for a unit of work, and the text has no name in it.
    private static readonly ConcurrentDictionary<int, string> Conditions = new();

    private readonly IReadOnlyList<SessionSetting> _expected;

    private AppliedSettings(IReadOnlyList<SessionSetting> expected)
    {
        _expected = expected;
    }

    /// <summary>Compares the settings in the batch of the statements that depend on them.</summary>
    /// <returns>The command, which the driver completes when each setting is the value of the session.</returns>
    public NpgsqlBatchCommand AddTo(NpgsqlBatch batch)
    {
        var command = new NpgsqlBatchCommand(
            Conditions.GetOrAdd(_expected.Count, static x => ConditionsOf(x))
        );

        for (var i = 0; i < _expected.Count; i++)
        {
            var setting = _expected[i];
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting.Name });
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting.Value });
        }

        batch.BatchCommands.Add(command);

        return command;
    }

    /// <summary>Reads the settings that the transaction has now, and says which one is not as it has to be.</summary>
    /// <exception cref="InvalidOperationException">One is missing or different.</exception>
    public async ValueTask EnsureAppliedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        CancellationToken cancellationToken
    )
    {
        await using var command = new NpgsqlCommand(
            QuestionOf(_expected.Count),
            connection,
            transaction
        );

        foreach (var setting in _expected)
        {
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting.Name });
        }

        await using var reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);

        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        for (var i = 0; i < _expected.Count; i++)
        {
            var applied = await reader.IsDBNullAsync(i, cancellationToken).ConfigureAwait(false)
                ? string.Empty
                : reader.GetString(i);

            ThrowUnlessEqual(_expected[i], applied);
        }
    }

    /// <summary>The settings to compare, or null for a session without values.</summary>
    public static AppliedSettings? Of(IReadOnlyList<SessionSetting> expected) =>
        expected.Count == 0 ? null : new AppliedSettings(expected);

    /// <summary>Whether a failure of the batch is a setting that is missing or different.</summary>
    public static bool IsRefusal(PostgresException failure) =>
        MarkedCondition.IsFailureOf(failure, Marker);

    private static string ConditionsOf(int settings) =>
        "SELECT " + string.Join(", ", Enumerable.Range(0, settings).Select(ConditionOf));

    // By the bytes of the texts, as in C#, whatever the collation of the database.
    private static string ConditionOf(int setting) =>
        MarkedCondition.Of(
            $"pg_catalog.current_setting(${(2 * setting) + 1}, true) = ${(2 * setting) + 2} COLLATE pg_catalog.\"C\"",
            $"{Marker}{setting}:"
        );

    private static string QuestionOf(int settings) =>
        "SELECT "
        + string.Join(
            ", ",
            Enumerable.Range(1, settings).Select(x => $"pg_catalog.current_setting(${x}, true)")
        );

    // A setting that a transaction set for itself is left empty after it, which a policy reads as none.
    private static void ThrowUnlessEqual(SessionSetting expected, string applied)
    {
        if (string.Equals(applied, expected.Value, StringComparison.Ordinal))
        {
            return;
        }

        var how =
            applied.Length == 0 ? "is missing" : "is different from the value given to the session";

        throw new InvalidOperationException(
            $"The setting '{expected.Name}' {how}. A session over your own connection writes no setting: set each "
                + "value in the transaction before the call, as with set_config(name, value, true), in the form that "
                + "Goodb writes it."
        );
    }
}
