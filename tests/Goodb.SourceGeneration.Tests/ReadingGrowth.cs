using System.Diagnostics;

namespace Goodb.SourceGeneration.Tests;

/// <summary>How much longer a long text takes to read than a short one (090, #269).</summary>
internal static class ReadingGrowth
{
    private const int Rounds = 15;

    /// <summary>
    /// The least time of reading <paramref name="large"/> over the least time of reading <paramref name="small"/>.
    /// What else the machine does only adds to a sample, so the least of several is the one nearest to the work. A
    /// round reads both, so that a busy stretch falls on the two alike.
    /// </summary>
    public static double Between(Action<string> read, string small, string large)
    {
        // What is not compiled yet would cost the first sample.
        read(small);

        var rounds = Enumerable
            .Range(0, Rounds)
            .Select(_ => (Small: TimeOf(read, small), Large: TimeOf(read, large)))
            .ToList();

        return rounds.Min(x => x.Large) / rounds.Min(x => x.Small);
    }

    private static TimeSpan TimeOf(Action<string> read, string text)
    {
        GC.Collect();
        var started = Stopwatch.GetTimestamp();
        read(text);

        return Stopwatch.GetElapsedTime(started);
    }
}
