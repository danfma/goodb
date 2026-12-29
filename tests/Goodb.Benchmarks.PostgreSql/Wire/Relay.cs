using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace Goodb.Benchmarks.PostgreSql.Wire;

/// <summary>
/// A TCP relay between a client and a server that holds what it forwards for a fixed time, standing for a network,
/// and counts what crosses it: round trips (the client sends again after the server has answered), and, of the
/// PostgreSQL protocol, the statements executed.
/// </summary>
public sealed class Relay : IDisposable
{
    private readonly TcpListener _listener;
    private readonly DnsEndPoint _target;
    private readonly TimeSpan _oneWayDelay;
    private readonly bool _readsProtocol;
    private readonly ConcurrentDictionary<Socket, byte> _activeSockets = new();
    private int _roundTrips;
    private int _statements;
    private int _resets;
    private int _prepared;

    public Relay(int port, DnsEndPoint target, TimeSpan roundTripDelay, bool readsProtocol = true)
    {
        if (roundTripDelay > TimeSpan.Zero && !OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException(
                "Sub-millisecond relay delay requires Linux (libc prctl/nanosleep)."
            );
        }

        _readsProtocol = readsProtocol;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _target = target;
        _oneWayDelay = roundTripDelay / 2;
        new Thread(Accept) { IsBackground = true }.Start();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int RoundTrips => Volatile.Read(ref _roundTrips);

    public int Statements => Volatile.Read(ref _statements);

    public int Resets => Volatile.Read(ref _resets);

    public int Prepared => Volatile.Read(ref _prepared);

    public void ResetCounts()
    {
        Volatile.Write(ref _roundTrips, 0);
        Volatile.Write(ref _statements, 0);
        Volatile.Write(ref _resets, 0);
        Volatile.Write(ref _prepared, 0);
    }

    public void Dispose()
    {
        _listener.Stop();

        foreach (var socket in _activeSockets.Keys)
        {
            DisposeSocket(socket);
        }
    }

    private void Accept()
    {
        while (NextClient() is { } client)
        {
            var server = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

            try
            {
                server.Connect(_target.Host, _target.Port);
            }
            catch (SocketException)
            {
                DisposeSocket(server);
                DisposeSocket(client);

                continue;
            }
            catch (ObjectDisposedException)
            {
                DisposeSocket(server);
                DisposeSocket(client);

                continue;
            }

            client.NoDelay = true;
            _activeSockets.TryAdd(client, 0);
            _activeSockets.TryAdd(server, 0);

            var pair = new SocketPair(client, server, Unregister);
            var conversation = new Conversation();
            Forward(client, server, bytes => Sent(conversation, bytes), pair);
            Forward(server, client, _ => conversation.HasAnswered = true, pair);
        }
    }

    private void Unregister(Socket socket)
    {
        _activeSockets.TryRemove(socket, out _);
        DisposeSocket(socket);
    }

    // Null once the listener has stopped.
    private Socket? NextClient()
    {
        try
        {
            return _listener.AcceptSocket();
        }
        catch (SocketException)
        {
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    private void Sent(Conversation conversation, ReadOnlySpan<byte> bytes)
    {
        if (conversation.HasAnswered)
        {
            conversation.HasAnswered = false;
            Interlocked.Increment(ref _roundTrips);
        }

        // What is not PostgreSQL's protocol, or is encrypted, is only counted in round trips.
        if (!_readsProtocol)
        {
            return;
        }

        var seen = conversation.Frontend.Read(bytes);
        Interlocked.Add(ref _statements, seen.Statements);
        Interlocked.Add(ref _resets, seen.Resets);
        Interlocked.Add(ref _prepared, seen.Prepared);
    }

    private void Forward(Socket from, Socket to, ReadAction observe, SocketPair pair)
    {
        var channel =
            _oneWayDelay > TimeSpan.Zero
                ? Channel.CreateUnbounded<(long Due, byte[] Bytes)>(
                    new UnboundedChannelOptions { SingleReader = true, SingleWriter = true }
                )
                : null;

        if (channel is not null)
        {
            new Thread(() => Release(channel.Reader, from, to, pair))
            {
                IsBackground = true,
            }.Start();
        }

        new Thread(() => Pump(from, to, observe, channel?.Writer, pair))
        {
            IsBackground = true,
        }.Start();
    }

    private void Pump(
        Socket from,
        Socket to,
        ReadAction observe,
        ChannelWriter<(long Due, byte[] Bytes)>? writer,
        SocketPair pair
    )
    {
        var buffer = new byte[64 * 1024];

        try
        {
            for (var read = from.Receive(buffer); read > 0; read = from.Receive(buffer))
            {
                var slice = buffer.AsSpan(0, read);
                observe(slice);

                if (writer is null)
                {
                    Send(to, slice);
                }
                else
                {
                    var due =
                        Stopwatch.GetTimestamp()
                        + (long)(_oneWayDelay.TotalSeconds * Stopwatch.Frequency);

                    if (!writer.TryWrite((due, slice.ToArray())))
                    {
                        break;
                    }
                }
            }
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            if (writer is null)
            {
                CloseSend(to);
                pair.ReleaseDirection();
            }
            else
            {
                writer.TryComplete();
            }
        }
    }

    private static void Release(
        ChannelReader<(long Due, byte[] Bytes)> reader,
        Socket from,
        Socket to,
        SocketPair pair
    )
    {
        Timer.TightenSlack();

        try
        {
            while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
            {
                while (reader.TryRead(out var item))
                {
                    Timer.SleepUntil(item.Due);
                    Send(to, item.Bytes);
                }
            }
        }
        catch (SocketException)
        {
            CloseReceive(from);
        }
        catch (ObjectDisposedException)
        {
            CloseReceive(from);
        }
        finally
        {
            CloseSend(to);
            pair.ReleaseDirection();
        }
    }

    private static void Send(Socket socket, ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length > 0)
        {
            bytes = bytes[socket.Send(bytes)..];
        }
    }

    private static void CloseSend(Socket socket)
    {
        try
        {
            socket.Shutdown(SocketShutdown.Send);
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    private static void CloseReceive(Socket socket)
    {
        try
        {
            socket.Shutdown(SocketShutdown.Receive);
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    private static void DisposeSocket(Socket socket)
    {
        try
        {
            socket.Dispose();
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    private delegate void ReadAction(ReadOnlySpan<byte> bytes);

    private sealed class SocketPair(Socket client, Socket server, Action<Socket> dispose)
    {
        private int _remaining = 2;

        public void ReleaseDirection()
        {
            if (Interlocked.Decrement(ref _remaining) == 0)
            {
                dispose(client);
                dispose(server);
            }
        }
    }

    private sealed class Conversation
    {
        public volatile bool HasAnswered;

        public FrontendMessages Frontend { get; } = new();
    }

    // Task.Delay and Thread.Sleep round to a millisecond, which is the whole delay: nanosleep does not. Linux only.
    private static class Timer
    {
        private const int SetTimerSlack = 29;

        public static void TightenSlack()
        {
            if (OperatingSystem.IsLinux())
            {
                _ = prctl(SetTimerSlack, 1, 0, 0, 0);
            }
        }

        public static void SleepUntil(long timestamp)
        {
            while (true)
            {
                var left = timestamp - Stopwatch.GetTimestamp();

                if (left <= 0)
                {
                    return;
                }

                var nanoseconds = (long)(left * (1_000_000_000.0 / Stopwatch.Frequency));

                var time = new TimeSpec
                {
                    Seconds = nanoseconds / 1_000_000_000,
                    Nanoseconds = nanoseconds % 1_000_000_000,
                };

                // Retry when POSIX signals (such as .NET GC suspension) interrupt nanosleep with EINTR.
                _ = nanosleep(ref time, IntPtr.Zero);
            }
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int nanosleep(ref TimeSpec request, IntPtr remaining);

        [DllImport("libc", SetLastError = true)]
        private static extern int prctl(int option, ulong a, ulong b, ulong c, ulong d);

        [StructLayout(LayoutKind.Sequential)]
        private struct TimeSpec
        {
            public long Seconds;
            public long Nanoseconds;
        }
    }
}
