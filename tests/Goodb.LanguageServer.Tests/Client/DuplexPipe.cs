using System.IO.Pipelines;

namespace Goodb.LanguageServer.Tests.Client;

/// <summary>A stream in memory: what is written to one end is read from the other.</summary>
internal sealed class DuplexPipe
{
    private readonly Pipe _pipe = new(new PipeOptions(pauseWriterThreshold: 0));

    public DuplexPipe()
    {
        Writing = _pipe.Writer.AsStream(leaveOpen: true);
        Reading = _pipe.Reader.AsStream(leaveOpen: true);
    }

    public Stream Writing { get; }

    public Stream Reading { get; }

    /// <summary>Ends the stream: who reads it comes to its end.</summary>
    public void Close() => _pipe.Writer.Complete();
}
