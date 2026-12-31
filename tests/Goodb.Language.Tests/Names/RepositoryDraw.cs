namespace Goodb.SourceGeneration.Names;

/// <summary>
/// The order in which the places of the repository are judged when only some of them are: a few of every project first,
/// one of each at a time, so that no project is left out once as many are judged as there are projects, and then any of
/// the rest, so that a large one has the most.
/// </summary>
internal static class RepositoryDraw
{
    // Many places offer nothing to judge, and of too few all of them may.
    private const int OfEveryProject = 16;

    /// <summary>Every place of <paramref name="projects"/> once, in an order that <paramref name="random"/> says.</summary>
    public static IReadOnlyList<T> Order<T>(
        IEnumerable<IReadOnlyCollection<T>> projects,
        Random random
    )
    {
        var shuffled = projects.Select(x => Shuffled(x, random)).ToList();

        return
        [
            .. Enumerable
                .Range(0, OfEveryProject)
                .SelectMany(turn => shuffled.SelectMany(x => x.Skip(turn).Take(1))),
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
