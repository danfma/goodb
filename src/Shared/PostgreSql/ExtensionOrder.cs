using Goodb.Abstractions.Providers;

namespace Goodb.PostgreSql;

/// <summary>The order in which extensions are activated: each after those that it requires.</summary>
/// <param name="session">A session of PostgreSQL. It is only read.</param>
internal sealed class ExtensionOrder(IDbSession session)
{
    private readonly ExtensionCatalog _catalog = new(session);

    /// <summary>The needs in that order; one that requires what is not there stays.</summary>
    public async ValueTask<IReadOnlyList<ExtensionNeed>> OfAsync(
        IReadOnlyList<ExtensionNeed> needs,
        CancellationToken cancellationToken
    )
    {
        var required = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var need in needs)
        {
            var facts = await _catalog
                .ExtensionAsync(need.Name, cancellationToken)
                .ConfigureAwait(false);

            required[need.Name] = [.. facts.Requires];
        }

        var waiting = needs.ToList();
        var ordered = new List<ExtensionNeed>(waiting.Count);

        while (waiting.Count > 0)
        {
            var next =
                waiting.FirstOrDefault(x =>
                    !required[x.Name].Any(name => waiting.Any(y => y.Name == name))
                ) ?? waiting[0];

            ordered.Add(next);
            waiting.Remove(next);
        }

        return ordered;
    }
}
