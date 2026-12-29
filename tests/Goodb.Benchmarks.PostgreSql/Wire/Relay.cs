using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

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
    private int _roundTrips;
    private int _statements;
    private int _resets;
    private int _prepared;

    public Relay(int port, DnsEndPoint target, TimeSpan roundTripDelay, bool readsProtocol = true)
    {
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

    public void Dispose() => _listener.Stop();

    private void Accept()
    {
        while (NextClient() is { } client)
        {
            var server = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            server.Connect(_target.Host, _target.Port);
            client.NoDelay = true;

            var conversation = new Conversation();
            Forward(client, server, bytes => Sent(conversation, bytes));
            Forward(server, client, _ => conversation.HasAnswered = true);
        }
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

    private void Forward(Socket from, Socket to, ReadAction observe)
    {
        var held = _oneWayDelay > TimeSpan.Zero ? new BlockingCollection<(long, byte[])>() : null;

        if (held is not null)
        {
            new Thread(() => Release(held, to)) { IsBackground = true }.Start();
        }

        new Thread(() =>
        {
            var buffer = new byte[64 * 1024];

            try
            {
                for (var read = from.Receive(buffer); read > 0; read = from.Receive(buffer))
                {
                    observe(buffer.AsSpan(0, read));

                    if (held is null)
                    {
                        Send(to, buffer.AsSpan(0, read));
                    }
                    else
                    {
                        var due =
                            Stopwatch.GetTimestamp()
                            + (long)(_oneWayDelay.TotalSeconds * Stopwatch.Frequency);

                        held.Add((due, buffer.AsSpan(0, read).ToArray()));
                    }
                }
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                if (held is null)
                {
                    Close(to);
                }
                else
                {
                    held.CompleteAdding();
                }
            }
        })
        {
            IsBackground = true,
        }.Start();
    }

    private static void Release(BlockingCollection<(long Due, byte[] Bytes)> held, Socket to)
    {
        Timer.TightenSlack();

        try
        {
            foreach (var (due, bytes) in held.GetConsumingEnumerable())
            {
                Timer.SleepUntil(due);
                Send(to, bytes);
            }
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            Close(to);
        }
    }

    private static void Send(Socket socket, ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length > 0)
        {
            bytes = bytes[socket.Send(bytes)..];
        }
    }

    private static void Close(Socket socket)
    {
        try
        {
            socket.Shutdown(SocketShutdown.Send);
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    private delegate void ReadAction(ReadOnlySpan<byte> bytes);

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
            _ = prctl(SetTimerSlack, 1, 0, 0, 0);
        }

        public static void SleepUntil(long timestamp)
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

            _ = nanosleep(ref time, IntPtr.Zero);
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
