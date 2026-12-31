namespace Goodb.SourceGeneration.Names;

/// <summary>
/// The order in which the places of the repository are judged when only some of them are: a few of every project first,
/// so that a small one is never left out, and then any of the rest, so that a large one has the most.
/// </summary>
internal static class RepositoryDraw
{
    private const int OfEveryProject = 8;

    /// <summary>Every place of <paramref name="projects"/> once, in an order that <paramref name="random"/> says.</summary>
    public static IReadOnlyList<T> Order<T>(
        IEnumerable<IReadOnlyCollection<T>> projects,
        Random random
    )
    {
        var shuffled = projects.Select(x => Shuffled(x, random)).ToList();

        return
        [
            .. shuffled.SelectMany(x => x.Take(OfEveryProject)),
            .. Shuffled(shuffled.SelectMany(x => x.Skip(OfEveryProject)), random),
        ];
    }

    private static T[] Shuffled<T>(IEnumerable<T> places, Random random)
    {
        var shuffled = places.ToArray();
        random.Shuffle(shuffled);

        return shuffled;
    }
}
