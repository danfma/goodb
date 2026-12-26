using Goodb.LanguageServer.Protocol;

namespace Goodb.LanguageServer.Sessions;

/// <summary>
/// The messages of the client in the order they came. A thread of its own reads them, so that the session knows, in the
/// middle of a diagnosis, that a newer edit is there.
/// </summary>
internal sealed class MessageQueue
{
    private readonly Queue<byte[]> _messages = [];
    private readonly MessageReader _reader;

    private bool _hasEnded;

    private MessageQueue(MessageReader reader) => _reader = reader;

    public bool HasNext
    {
        get
        {
            lock (_messages)
            {
                return _messages.Count > 0;
            }
        }
    }

    /// <summary>Waits for the next message; <see langword="null"/> when the stream of the client has ended.</summary>
    public byte[]? Take()
    {
        lock (_messages)
        {
            while (_messages.Count == 0 && !_hasEnded)
            {
                Monitor.Wait(_messages);
            }

            return _messages.TryDequeue(out var message) ? message : null;
        }
    }

    private void Fill()
    {
        try
        {
            while (_reader.Read() is { } message)
            {
                Add(message);
            }
        }
        catch (IOException)
        {
            // The stream broke instead of ending, and the client is gone all the same.
        }

        End();
    }

    private void Add(byte[] message)
    {
        lock (_messages)
        {
            _messages.Enqueue(message);
            Monitor.Pulse(_messages);
        }
    }

    /// <summary>No more messages will come: those that are there are taken, and then none.</summary>
    public void End()
    {
        lock (_messages)
        {
            _hasEnded = true;
            Monitor.Pulse(_messages);
        }
    }

    /// <summary>A queue that is being filled. Its thread ends with the stream, or with the process.</summary>
    public static MessageQueue Over(MessageReader reader)
    {
        var queue = new MessageQueue(reader);
        var thread = new Thread(queue.Fill) { IsBackground = true, Name = "Messages" };
        thread.Start();

        return queue;
    }
}
