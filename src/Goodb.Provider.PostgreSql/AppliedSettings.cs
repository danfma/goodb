using Goodb.Abstractions.Sessions;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// The session values that the application applies to its own transaction (067). Goodb writes none of them: it reads them
/// and compares, each time, for the application may change one, or roll back a savepoint that restores the former one,
/// between two calls. No message holds a value.
/// </summary>
internal sealed class AppliedSettings
{
    private readonly IReadOnlyList<SessionSetting> _expected;
    private readonly string _question;

    private AppliedSettings(IReadOnlyList<SessionSetting> expected)
    {
        _expected = expected;

        _question =
            "SELECT "
            + string.Join(
                ", ",
                Enumerable
                    .Range(1, expected.Count)
                    .Select(x => $"pg_catalog.current_setting(${x}, true)")
            );
    }

    /// <summary>The settings to compare, or null for a session without values.</summary>
    public static AppliedSettings? Of(IReadOnlyList<SessionSetting> expected) =>
        expected.Count == 0 ? null : new AppliedSettings(expected);

    /// <summary>Reads the settings that the transaction has now.</summary>
    /// <exception cref="InvalidOperationException">One is missing or different.</exception>
    public async ValueTask EnsureAppliedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        CancellationToken cancellationToken
    )
    {
        await using var command = new NpgsqlCommand(_question, connection, transaction);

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
