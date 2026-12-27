using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Whether a data source of the application reads and writes arrays, which collections travel as. Without them the
/// driver refuses only the first collection, so the first session asks, once for the data source.
/// </summary>
internal sealed class ArraySupport
{
    private const string Missing =
        "Goodb needs arrays, and this NpgsqlDataSource was built without them. Where it is built with "
        + "NpgsqlSlimDataSourceBuilder, add 'builder.EnableArrays();' before 'builder.Build()'.";

    private volatile bool _isThere;

    public ValueTask RequireAsync(
        NpgsqlConnection connection,
        CancellationToken cancellationToken
    ) => _isThere ? ValueTask.CompletedTask : AskAsync(connection, cancellationToken);

    // The driver finds how to write each parameter, in their order, before it sends anything. The second one has no
    // value, which it refuses too: it is reached when the array is taken, and nothing is sent either way.
    private async ValueTask AskAsync(
        NpgsqlConnection connection,
        CancellationToken cancellationToken
    )
    {
        await using var command = new NpgsqlCommand("SELECT $1, $2", connection);
        command.Parameters.Add(new NpgsqlParameter<int[]> { TypedValue = [] });
        command.Parameters.Add(new NpgsqlParameter());

        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidCastException refused)
        {
            throw new InvalidOperationException(Missing, refused);
        }
        catch (InvalidOperationException x)
            when (x is not ObjectDisposedException && connection.State == ConnectionState.Open)
        {
            // The refusal of the second parameter, not one of a connection that is gone.
        }

        _isThere = true;
    }
}
