using System.Diagnostics;
using System.Runtime;

namespace Goodb.SourceGeneration.Tests;

/// <summary>How much longer a long text takes to read than a short one (090, #269).</summary>
internal static class ReadingGrowth
{
    private const int Rounds = 15;

    // Above what the longest of the texts allocates, about 50 MB.
    private const long Allowance = 128 * 1024 * 1024;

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

    // A collection costs what survives it, which grows with the text and starts only past some size: it would be
    // measured in the long reading and not in the short one. So none runs while the clock does.
    private static TimeSpan TimeOf(Action<string> read, string text)
    {
        // Collects first, so that each reading starts from the same heap. Where the runtime cannot set the memory
        // aside, the reading is timed with collections.
        GC.TryStartNoGCRegion(Allowance);

        try
        {
            var started = Stopwatch.GetTimestamp();
            read(text);

            return Stopwatch.GetElapsedTime(started);
        }
        finally
        {
            // A reading that allocates more than the allowance, as a faulty one may, has left the region by itself.
            if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
            {
                GC.EndNoGCRegion();
            }
        }
    }
}
