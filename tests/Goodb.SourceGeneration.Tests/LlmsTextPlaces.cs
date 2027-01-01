namespace Goodb.SourceGeneration.Tests;

/// <summary>What a row of <c>llms.txt</c> is written in.</summary>
internal enum LlmsTextLanguage
{
    /// <summary>GoodbQL, after the schema and the units of <c>llms.txt</c>.</summary>
    GoodbQl,

    /// <summary>C# of an application over them.</summary>
    CSharp,

    /// <summary>A property of the project.</summary>
    Project,
}

/// <summary>The code around a sample, which stands at <c>$</c>.</summary>
internal sealed record LlmsTextSource(
    LlmsTextLanguage Language,
    string Around,
    string Project = ""
);

/// <summary>Where the wrong and the right of a row stand.</summary>
internal sealed record LlmsTextPlace(LlmsTextSource Wrong, LlmsTextSource Right);

/// <summary>
/// The place of each row of the tables of <c>llms.txt</c>, by what the row calls wrong. A cell with several samples takes
/// a place for each, or one for all.
/// </summary>
internal static class LlmsTextPlaces
{
    /// <summary>Rows that only <c>goodb migration</c> or a person can tell.</summary>
    public static readonly IReadOnlyList<string> OutsideOfTheBuild =
    [
        "`external entity` over a view",
        "`goodb migration apply` of a file that nobody read",
    ];

    private const string Books = "query q(PARAMETERS) { from b in Book $ select b }";

    private static readonly LlmsTextPlace Declaration = GoodbQl("$");

    private static readonly LlmsTextPlace Statement = CSharp("Guid id");

    private static readonly LlmsTextPlace OfBooks = Units(Books);

    private static readonly LlmsTextPlace PageOfBooks = Units(
        "query q() { from b in Book order by b.id $ select b }"
    );

    private static readonly LlmsTextPlace SelectOfBooks = Units(
        "query q(PARAMETERS) { from b in Book $ }"
    );

    private static readonly LlmsTextPlace SelectOfAuthors = Units(
        "query q() { from a in Author $ }"
    );

    private static readonly LlmsTextPlace SelectOfCustomers = Units(
        "query q() { from c in Customer select { value = $ } }"
    );

    private static readonly LlmsTextPlace SelectOfGroups = Units(
        "query q() { from b in Book group b by b.author into g $ }"
    );

    private static readonly LlmsTextPlace SetOfBook = Units(
        "mutation m(id: Uuid, author_id: Long) { update Book b where b.id == id set { $ } }"
    );

    private static readonly LlmsTextPlace Member = GoodbQl("entity Shelf { key: Int @primary; $ }");

    private static readonly LlmsTextPlace Header = Units("$ { delete Review r where r.id == id }");

    private static readonly LlmsTextPlace Body = Units("mutation m(id: Uuid, name: String) { $ }");

    /// <summary>The places, by what the row calls wrong.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<LlmsTextPlace>> ByRow =
        new Dictionary<string, IReadOnlyList<LlmsTextPlace>>
        {
            // What builds and is still wrong.
            [
                """`var found = await session.Search(["draft"], 20); var total = await session.BookCount();`"""
            ] = [Statement],
            [
                """`var author = await session.AddAuthor("Ada"); await session.AddBook(id, "1", "Notes", 90, 9.90m, new AuthorKey(author.Id));`"""
            ] = [Statement],
            [
                "`foreach (var x in reviews) { await session.RememberReview(x.Id, book, x.Rating); }`"
            ] = [CSharp("BookKey book, IReadOnlyList<NewReview> reviews")],
            ["`foreach (var id in ids) { await session.BookPage(id); }`"] =
            [
                CSharp("IReadOnlyList<Guid> ids") with
                {
                    Right = Declaration.Right,
                },
            ],
            ["`query every_review() { from r in Review select r }` — for many rows"] =
            [
                Declaration,
            ],
            ["`order by b.price take 20`"] = [OfBooks],
            ["`select b` — by habit"] = [SelectOfBooks],
            ["""`var any = (await session.Search(["draft"], 1)).Count > 0;`"""] =
            [
                Statement with
                {
                    Right = Declaration.Right,
                },
            ],
            ["`where k.tenant_id == tenant` — in each unit"] =
            [
                new(
                    GoodbQl("query q(tenant: Uuid) { from k in Booking $ select k }").Wrong,
                    GoodbQl("entity Desk { id: Uuid @primary; tenant_id: Uuid; rules { $ } }").Right
                ),
            ],
            [
                "`if (rating is < 1 or > 5) { throw new ArgumentOutOfRangeException(nameof(rating)); }`"
            ] = [CSharp("int rating", "$ await Task.CompletedTask;") with { Right = Member.Right }],
            ["`writer: Author`"] = [Member],
            ["`where b.id == id set { b.title = title }`"] =
            [
                Units("mutation m(id: Uuid, version: Int, title: String) { update Book b $ }"),
            ],
            ["`where (k.until in zone tz).date >= day` — for an end that is exclusive"] =
            [
                Units("query q(tz: String, day: Date) { from k in Booking $ select k }"),
            ],

            // Mistakes that the build tells.
            ["`from Book b`"] = [Units("query q() { $ select b }")],
            ["`where b.id == @id`"] = [OfBooks],
            ["`where title == p`"] = [OfBooks],
            ["`order by b.price desc`"] = [OfBooks],
            ["`orderby b.price`, `limit 5`, `offset 5`"] = [OfBooks, PageOfBooks, PageOfBooks],
            [
                """`where b.pages > 1 and b.pages < 9`, `where b.pages < 1 or b.pages > 9`, `where not contains(b.title, "x")`"""
            ] = [OfBooks],
            ["`where b.translator == null`"] = [OfBooks],
            ["`where b.title == text` — `text: String? = null`"] = [OfBooks],
            ["""`delete Book b where b.isbn == isbn \|\| b.title == p` — `p: String?`"""] =
            [
                Units("mutation m(isbn: String, p: String?) { $ }"),
            ],
            ["`where b.title == p or where b.isbn == p`"] = [OfBooks],
            ["`where b.title like p`"] = [OfBooks],
            ["`where k.until + 30 < now()`, `where k.until > minutes(5) + k.starts_at`"] =
            [
                Units("query q() { from k in Booking $ select k }"),
            ],
            ["`where k.until > k.starts_at + 1`, `where (k.until in zone tz).date == 1 + day`"] =
            [
                Units("query q(tz: String, day: Date) { from k in Booking $ select k }"),
            ],
            ["`where b.author == author_id`"] = [OfBooks],
            ["`b.author = author_id`"] = [SetOfBook],
            ["`select b.title`"] = [SelectOfBooks],
            ["`select { }`, `select b { id, title }`"] = [SelectOfBooks],
            ["`select a { books: { title } }` — a `Set` without the key"] = [SelectOfAuthors],
            ["`select a { books: { id; chapters: { number } } }` — a collection in a collection"] =
            [
                SelectOfAuthors,
            ],
            ["`returning { }`, `returning one b.metadata` — optional"] =
            [
                Units(
                    "mutation m(id: Uuid) { update Book b where b.id == id set { b.pages = 1 } $ }"
                ),
            ],
            ["`c.orders.Count()`, `c.orders.Sum(o => o.total)`"] = [SelectOfCustomers],
            ["`sum(c.orders.each.total * 2)`, `count(c.orders.each)`"] = [SelectOfCustomers],
            ["`select { n = count(b) }` — of a row"] = [SelectOfBooks],
            ["`group b by b.author`"] =
            [
                Units("query q() { from b in Book $ select { g.author; n = count(g) } }"),
            ],
            ["`group b by b.metadata into g`"] =
            [
                Units("query q() { from b in Book $ select { n = count(g) } }"),
            ],
            [
                "`select { b.title }`, `select { n = count(from x in g order by x.title) }` — after `into g`"
            ] = [SelectOfGroups],
            ["`select { r.rating }` — `r` of a `left join`"] =
            [
                Units("query q() { from b in Book left join r in b.reviews $ }"),
            ],
            ["`take 5` — without `order by`"] = [OfBooks],
            ["`take 1 per b.author`, `pick 1 per b.author` — without `order by`"] =
            [
                new(PageOfBooks.Wrong, OfBooks.Right),
                OfBooks,
            ],
            ["`where lower(b.title) == p` — where SQLite is one of the databases"] = [OfBooks],
            ["`mutation m(id: Uuid, body: String? = null)`"] = [Header],
            ["`query q(size: Int = 20, id: Uuid)`"] =
            [
                GoodbQl("$ { from b in Book where b.id == id order by b.id take size select b }"),
            ],
            ["`stream mutation m(id: Uuid)`"] = [Header],
            ["`b.version = 1` — a `@concurrency` or `@generated` member"] = [SetOfBook],
            ["`with a = (insert Author x { x.name = name } returning x)`"] =
            [
                Units(
                    "mutation m(id: Uuid, name: String) { atomic { $; update Book b where b.id == id set { b.author = a } } }"
                ),
            ],
            [
                "`with a = (insert Author x { x.name = name }); update Book b where b.id == id set { b.author = a }`"
            ] = [Body],
            ["`id: uuid`, `name: string`, `pages: int`"] = [Member],
            ["`id: Uuid name: String`"] = [Member],
            ["`@max_length(9) name: String`"] = [Member],
            ["`rules { unique(code) }`"] =
            [
                new(
                    GoodbQl("entity Shelf { key: Int @primary; code: String; $ }").Wrong,
                    Member.Right
                ),
            ],
            ["""`code: String @index(where: code == "a")`"""] = [Member],
            ["""`code: String @check("length(code) = 3")`"""] = [Member],
            ["""`entity Shelf @table("shelves") { id: Uuid @primary }`"""] = [Declaration],
            ["`-- comment`"] = [Declaration],
            ["`await session.CommitAsync();`"] = [Statement],

            // What an earlier version took.
            [
                "`@unique(book, position) entity Shelf { id: Uuid @primary; book: Book; position: Int }`"
            ] = [Declaration],
            ["`room: Room(tenant_id: tenant_id, code: room_code)`"] =
            [
                GoodbQl("entity Desk { id: Uuid @primary; tenant_id: Uuid; $ }"),
            ],
            ["`c.orders.Any(o => o.quantity > 1)`"] = [SelectOfCustomers],
            ["`code: String @length(8)`"] = [Member],
            ["`entity Date { id: Uuid @primary }` — the name of a type"] = [Declaration],
            ["`var id = book.AuthorId;`"] = [CSharp("Book book", "$ await Task.CompletedTask;")],
            ["`await session.GetAsync<Book>(id);`"] = [Statement],
            ["`query q(text: optional String)`"] =
            [
                GoodbQl("$ { from b in Book where b.title == text when text select b }"),
            ],
            ["`<GoodbDatabase>PostgreSql</GoodbDatabase>`"] =
            [
                Alike(new(LlmsTextLanguage.Project, "$")),
            ],
            ["`policy(tenant_id == session.tenant_id)` — in a project of `Sqlite` alone"] =
            [
                Alike(
                    new(
                        LlmsTextLanguage.GoodbQl,
                        "entity Desk { id: Uuid @primary; tenant_id: Uuid; rules { $ } }",
                        "<GoodbDatabases>Sqlite</GoodbDatabases>"
                    )
                ),
            ],
            ["""`new PreparedStatement("SELECT 1", static _ => { });`"""] =
            [
                CSharp("Guid id", "_ = $ await Task.CompletedTask;"),
            ],
            [
                "`query q() { from b in Book order by b.id take 5 for update of b skip locked select b }`"
            ] = [Declaration],
        };

    private static LlmsTextPlace GoodbQl(string around) =>
        Alike(new(LlmsTextLanguage.GoodbQl, around));

    // The parameters that the samples of units name.
    private static LlmsTextPlace Units(string around) =>
        GoodbQl(
            around.Replace(
                "PARAMETERS",
                "id: Uuid, p: String, author: Author, author_id: Long, text: String? = null",
                StringComparison.Ordinal
            )
        );

    private static LlmsTextPlace CSharp(string parameters, string around = "$") =>
        Alike(
            new(
                LlmsTextLanguage.CSharp,
                $$"""
                using System;
                using System.Collections.Generic;
                using System.Threading.Tasks;
                using Goodb.Abstractions.Querying;
                using Goodb.Abstractions.Sessions;
                using Schema.Bookshop;

                public static class Application
                {
                    public static async Task Run(
                        ISession session, {{parameters}})
                    {
                        {{around}}
                    }
                }
                """
            )
        );

    private static LlmsTextPlace Alike(LlmsTextSource source) => new(source, source);
}
