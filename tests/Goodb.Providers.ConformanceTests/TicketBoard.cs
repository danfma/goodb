using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Catalog;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The tickets the predicate tests choose from.</summary>
internal static class TicketBoard
{
    public static readonly Guid Ada = Guid.NewGuid();

    public static async Task SeedAsync(ISession session)
    {
        await session.CreateAuthorWithArticle(Ada, "ada", Guid.NewGuid(), "notes");

        await AddAsync(session, "a-published", "published", priority: 1, done: false, 1, 2);
        await AddAsync(session, "b-draft-done", "draft", priority: 7, done: true, 5, 3);
        await AddAsync(session, "c-draft-owned", "draft", priority: 3, done: false, 4, 4);
        await AddAsync(session, "urgent", "review", priority: 9, done: false, 6, 8);

        var owned = await AddAsync(session, "d-annotated", "review", 2, done: false, 2, 9);
        await session.AssignTicket(owned, Ada, "keep");

        var quoted = await AddAsync(session, "e-quoted", "review", 2, done: false, 9, 9);
        await session.AssignTicket(quoted, Ada, "say \"no\"\ntwice");
    }

    public static async Task<Guid> AddAsync(
        ISession session,
        string title,
        string status,
        int priority,
        bool done,
        int opened,
        int closed
    )
    {
        var id = Guid.NewGuid();
        await session.CreateTicket(id, title, status, priority, done, opened, closed);

        return id;
    }

    public static async Task<string> TitlesAsync(IAsyncEnumerable<Ticket> tickets)
    {
        var titles = new List<string>();

        await foreach (var ticket in tickets)
        {
            titles.Add(ticket.Title);
        }

        return string.Join(",", titles);
    }
}
