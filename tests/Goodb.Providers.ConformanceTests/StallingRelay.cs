using System.Net;
using System.Net.Sockets;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The wire between a client and its real PostgreSQL server, which can hold back what the server answers. It is how a
/// statement that no lock of the database can stall, as a rollback, is kept waiting.
/// </summary>
internal sealed class StallingRelay : IAsyncDisposable
{
    // A socket and not a TcpListener, which fails with a null reference when it is stopped as it begins to accept.
    private readonly Socket _listener = new(
        AddressFamily.InterNetwork,
        SocketType.Stream,
        ProtocolType.Tcp
    );

    private readonly CancellationTokenSource _closing = new();
    private readonly string _host;
    private readonly int _serverPort;
    private readonly int _relayPort;
    private readonly Task _accepting;
    private readonly Lock _links = new();
    private volatile TaskCompletionSource? _stall;
    private volatile int _epoch;
    private int _trips;
    private List<Socket> _clients = [];
    private bool _isClosed;

    private StallingRelay(string host, int port)
    {
        _host = host;
        _serverPort = port;
        _listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        _listener.Listen();
        _relayPort = ((IPEndPoint)_listener.LocalEndPoint!).Port;
        _accepting = AcceptAsync();
    }

    /// <summary>A relay to the server of <paramref name="connectionString"/>.</summary>
    public static StallingRelay To(string connectionString)
    {
        var server = new NpgsqlConnectionStringBuilder(connectionString);

        return new StallingRelay(server.Host!, server.Port);
    }

    /// <summary>The same database, reached through this relay.</summary>
    public string Through(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Host = IPAddress.Loopback.ToString(),
            Port = _relayPort,
            SslMode = SslMode.Disable,
        };

        return builder.ConnectionString;
    }

    public void Stall() =>
        _stall = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Resume() => _stall?.TrySetResult();

    /// <summary>
    /// How many times a client spoke after the server had answered it: the round trips of what was sent since
    /// <see cref="CountTrips"/>.
    /// </summary>
    public int Trips => Volatile.Read(ref _trips);

    public void CountTrips()
    {
        Volatile.Write(ref _trips, 0);
        _epoch++;
    }

    /// <summary>
    /// Cuts every link that is there, with what the server answered and was held back. New ones are linked again.
    /// </summary>
    public void Cut()
    {
        // Taken at once: who is cut may link again before the last of them is.
        foreach (var client in TakeClients())
        {
            client.Close(0);
        }

        var stall = _stall;
        _stall = null;
        stall?.TrySetResult();
    }

    /// <summary>No new link is made from now on: the server cannot be reached.</summary>
    public void Close()
    {
        lock (_links)
        {
            _isClosed = true;
        }

        _listener.Dispose();
        Cut();
    }

    public async ValueTask DisposeAsync()
    {
        Resume();
        await _closing.CancelAsync();
        _listener.Dispose();
        await _accepting;
        _closing.Dispose();
    }

    private List<Socket> TakeClients()
    {
        lock (_links)
        {
            var clients = _clients;
            _clients = [];

            return clients;
        }
    }

    // False when it was accepted as the relay closed.
    private bool TryKeep(Socket client)
    {
        lock (_links)
        {
            if (_isClosed)
            {
                return false;
            }

            _clients.Add(client);

            return true;
        }
    }

    private async Task AcceptAsync()
    {
        var links = new List<Task>();

        try
        {
            while (true)
            {
                var client = await _listener.AcceptAsync(_closing.Token);
                links.Add(LinkAsync(client));
            }
        }
        catch (Exception exception)
            when (exception
                    is OperationCanceledException
                        or SocketException
                        or InvalidOperationException
            )
        {
            // Closed: no more links.
        }

        await Task.WhenAll(links);
    }

    private async Task LinkAsync(Socket client)
    {
        using var near = client;

        if (!TryKeep(client))
        {
            return;
        }

        using var far = new TcpClient();

        try
        {
            await far.ConnectAsync(_host, _serverPort, _closing.Token);

            await using var nearStream = new NetworkStream(near, ownsSocket: true);
            var turn = new Turn();

            await Task.WhenAny(
                PumpAsync(nearStream, far.GetStream(), turn, stalls: false),
                PumpAsync(far.GetStream(), nearStream, turn, stalls: true)
            );
        }
        catch (Exception exception)
            when (exception
                    is OperationCanceledException
                        or SocketException
                        or IOException
                        or InvalidOperationException
            )
        {
            // The server refused it, or it was cut while it was made: there is no link.
        }
    }

    private async Task PumpAsync(NetworkStream from, NetworkStream to, Turn turn, bool stalls)
    {
        var buffer = new byte[8192];

        try
        {
            while (true)
            {
                var read = await from.ReadAsync(buffer, _closing.Token);

                if (read == 0)
                {
                    break;
                }

                if (stalls)
                {
                    turn.ServerSpoke();
                }
                else if (turn.ClientSpeaks(_epoch))
                {
                    Interlocked.Increment(ref _trips);
                }

                if (stalls && _stall is { } stall)
                {
                    await stall.Task;
                }

                await to.WriteAsync(buffer.AsMemory(0, read), _closing.Token);
            }
        }
        catch (Exception exception)
            when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // One end hung up, or the relay is closing: the link is over.
        }
    }

    // Who spoke last on one link. The first words of a client after CountTrips open a trip too.
    private sealed class Turn
    {
        private volatile bool _serverSpoke = true;
        private int _epoch;

        public void ServerSpoke() => _serverSpoke = true;

        public bool ClientSpeaks(int epoch)
        {
            var opens = _serverSpoke || epoch != _epoch;
            _serverSpoke = false;
            _epoch = epoch;

            return opens;
        }
    }
}
