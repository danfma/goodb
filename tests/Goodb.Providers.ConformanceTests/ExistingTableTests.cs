using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.A;
using Goodb.Providers.ConformanceTests.Schema.AB;
using Goodb.Providers.ConformanceTests.Schema.Lib;
using Goodb.Providers.ConformanceTests.Schema.Shelf;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 027: what SQLite calls a table, and tables that another tool created.</summary>
public sealed class ExistingTableTests
{
    private static readonly string[] LibraryWork =
    [
        "Borges: El Aleph, Ficciones",
        "Ficciones by Borges, El Aleph by Borges",
        "1 1",
    ];

    [Test]
    public async Task Modules_that_an_underscore_confused_have_each_its_table()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddC(1, "of module a_b");
            await session.AddBC(1, "of module a");
            await session.AddBC(2, "only of module a");
            await session.AddHolder(10, 1);
            await session.AddKeeper(20, 2);

            return
            [
                .. (await session.CLabels().ToListAsync()).Select(x => x.Label),
                .. (await session.BCLabels().ToListAsync()).Select(x => x.Label),
                .. (await session.HolderItems().ToListAsync()).Select(x => x.Item.Label),
                .. (await session.KeeperItems().ToListAsync()).Select(x => x.Item.Label),
                await Refusal(async () => await session.AddHolder(11, 2)),
            ];
        });

        var expected = new[]
        {
            "of module a_b",
            "of module a",
            "only of module a",
            "of module a_b",
            "only of module a",
            "refused",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Sqlite_names_a_table_after_its_module_and_entity_with_a_dot()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        var tables = await harness.RowsAsync(
            "SELECT name FROM sqlite_master WHERE type = 'table' AND (name GLOB 'a[._]*' OR name = 'dot.ted') ORDER BY name"
        );

        await Assert
            .That(tables)
            .IsEquivalentTo(["a.b_c", "a.keeper", "a_b.c", "a_b.holder", "dot.ted"]);
    }

    [Test]
    public async Task A_table_name_of_its_own_may_hold_a_dot()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddDotted(1, "dotted");

            return [.. (await session.DottedLabels().ToListAsync()).Select(x => x.Label)];
        });

        await Assert.That(postgres).IsEquivalentTo(["dotted"]);
        await Assert.That(sqlite).IsEquivalentTo(["dotted"]);
    }

    [Test]
    [Arguments("postgres", "CREATE SCHEMA lib;", "lib.author", "lib.book")]
    [Arguments("sqlite", "", "\"lib.author\"", "\"lib.book\"")]
    public async Task Tables_created_by_hand_are_read_and_written(
        string provider,
        string setup,
        string author,
        string book
    )
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);

        await harness.ExecuteAsync(
            $"{setup} CREATE TABLE {author} (id integer PRIMARY KEY, name text NOT NULL, extra text DEFAULT 'theirs'); "
                + $"CREATE TABLE {book} (id integer PRIMARY KEY, title text NOT NULL, "
                + $"author_id integer NOT NULL REFERENCES {author} (id));"
        );

        await Assert.That(await WorkTheLibrary(harness, author, book)).IsEquivalentTo(LibraryWork);

        // A column that the schema does not declare gets what the database gives it.
        await Assert
            .That(await harness.RowsAsync($"SELECT extra FROM {author}"))
            .IsEquivalentTo(["theirs"]);
    }

    [Test]
    [Arguments("postgres", "CREATE SCHEMA lib;", "lib.author", "lib.book")]
    [Arguments("sqlite", "", "\"lib.author\"", "\"lib.book\"")]
    public async Task References_are_followed_without_a_foreign_key(
        string provider,
        string setup,
        string author,
        string book
    )
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);

        await harness.ExecuteAsync(
            $"{setup} CREATE TABLE {author} (id integer PRIMARY KEY, name text NOT NULL); "
                + $"CREATE TABLE {book} (id integer PRIMARY KEY, title text NOT NULL, author_id integer NOT NULL);"
        );

        await Assert.That(await WorkTheLibrary(harness, author, book)).IsEquivalentTo(LibraryWork);
    }

    [Test]
    [Arguments("postgres", "CREATE SCHEMA lib;", "lib.author")]
    [Arguments("sqlite", "", "\"lib.author\"")]
    public async Task A_null_in_a_member_that_is_not_optional_fails_the_read(
        string provider,
        string setup,
        string author
    )
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);

        await harness.ExecuteAsync(
            $"{setup} CREATE TABLE {author} (id integer PRIMARY KEY, name text); "
                + $"INSERT INTO {author} VALUES (1, NULL); "
                + $"CREATE TABLE {author.Replace("author", "book", StringComparison.Ordinal)} "
                + "(id integer PRIMARY KEY, title text, author_id integer);"
        );

        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(async () => await session.LibAuthors().ToListAsync()).Throws<Exception>();
    }

    // As the schema guide says to take a database of an earlier version to the new names.
    [Test]
    public async Task Sqlite_tables_of_an_earlier_version_work_once_renamed()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("sqlite");

        await harness.ExecuteAsync(
            """
            CREATE TABLE "lib_author" ("id" INTEGER NOT NULL PRIMARY KEY, "name" TEXT NOT NULL);
            CREATE TABLE "lib_book" ("id" INTEGER NOT NULL PRIMARY KEY, "title" TEXT NOT NULL,
              "author_id" INTEGER NOT NULL,
              CONSTRAINT "book_author_id_fkey" FOREIGN KEY ("author_id") REFERENCES "lib_author" ("id"));
            INSERT INTO "lib_author" VALUES (7, 'Kept');
            """
        );

        await harness.ExecuteAsync(
            """
            ALTER TABLE "lib_author" RENAME TO "lib.author";
            ALTER TABLE "lib_book" RENAME TO "lib.book";
            """
        );

        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddLibBook(1, "Ficciones", 7);
        var authors = await session.LibAuthors().ToListAsync();

        await Assert.That(authors.Single().Books.Single().Title).IsEqualTo("Ficciones");
        await Assert
            .That(await Refusal(async () => await session.AddLibBook(2, "x", 99)))
            .IsEqualTo("refused");
    }

    // What the schema guide warns about.
    [Test]
    public async Task Sqlite_schema_creation_makes_empty_tables_beside_those_of_an_earlier_version()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("sqlite");

        await harness.ExecuteAsync(
            """CREATE TABLE "lib_author" ("id" INTEGER PRIMARY KEY, "name" TEXT NOT NULL); INSERT INTO "lib_author" VALUES (7, 'Kept');"""
        );

        await GoodbSqlite.EnsureCreatedAsync(harness.ConnectionString);

        await Assert
            .That(await harness.RowsAsync("""SELECT count(*) FROM "lib.author" """))
            .IsEquivalentTo(["0"]);
    }

    // What ORM013 rests on: SQLite ignores the case of ASCII letters in a quoted name, and of no other.
    [Test]
    public async Task Sqlite_keeps_apart_names_that_differ_in_the_case_of_other_letters()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("sqlite");

        await harness.ExecuteAsync(
            """CREATE TABLE "Ab" (x); CREATE TABLE "é" (x); CREATE TABLE "É" (x);"""
        );

        await Assert
            .That(async () => await harness.ExecuteAsync("""CREATE TABLE "aB" (x)"""))
            .Throws<SqliteException>();
    }

    [Test]
    [Arguments("postgres", "CREATE SCHEMA shelf;", "shelf.tbl_writers", "shelf.tbl_works")]
    [Arguments("sqlite", "", "tbl_writers", "tbl_works")]
    public async Task Tables_named_by_db_are_read_and_written_under_that_name(
        string provider,
        string setup,
        string writers,
        string works
    )
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);

        await harness.ExecuteAsync(
            $"{setup} CREATE TABLE {writers} (writer_pk integer PRIMARY KEY, full_name text NOT NULL UNIQUE); "
                + $"CREATE TABLE {works} (id integer PRIMARY KEY, title text NOT NULL, "
                + $"writer_id integer NOT NULL REFERENCES {writers} (writer_pk));"
        );

        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddWriter(1, "Borges");
        await session.AddWork(1, "Fictions", 1);
        await session.AddWork(2, "El Aleph", 1);
        await session.AddWork(3, "To remove", 1);
        await session.RetitleWork(1, "Ficciones");
        await session.RemoveWork(3);

        var written = (await session.Writers().ToListAsync()).Single();
        var read = await session.WorksOf("Borges").ToListAsync();

        await Assert.That(written.Name).IsEqualTo("Borges");

        await Assert
            .That(written.Works.Select(x => x.Title))
            .IsEquivalentTo(["Ficciones", "El Aleph"]);

        await Assert
            .That(read.Select(x => $"{x.Title} by {x.Writer}"))
            .IsEquivalentTo(["Ficciones by Borges", "El Aleph by Borges"]);

        await Assert
            .That(await harness.RowsAsync($"SELECT writer_id FROM {works} ORDER BY id"))
            .IsEquivalentTo(["1", "1"]);

        await Assert
            .That(await Refusal(async () => await session.AddWork(4, "x", 99)))
            .IsEqualTo("refused");
    }

    [Test]
    public async Task Sqlite_schema_creation_names_a_table_exactly_as_db_says()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");

        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE '%tbl%' ORDER BY name"
                )
            )
            .IsEquivalentTo(["tbl_writers", "tbl_works"]);

        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT \"table\" FROM pragma_foreign_key_list('tbl_works')"
                )
            )
            .IsEquivalentTo(["tbl_writers"]);
    }

    [Test]
    public async Task Postgres_keeps_a_table_named_by_db_in_the_schema_of_its_module()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT schemaname || '.' || tablename FROM pg_tables WHERE tablename LIKE 'tbl%' ORDER BY 1"
                )
            )
            .IsEquivalentTo(["shelf.tbl_works", "shelf.tbl_writers"]);
    }

    // Insert, read, update and delete, through a reference and a collection.
    private static async Task<IReadOnlyList<string>> WorkTheLibrary(
        ProviderHarness harness,
        string author,
        string book
    )
    {
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddLibAuthor(1, "Borges");
        await session.AddLibBook(1, "Fictions", 1);
        await session.AddLibBook(2, "El Aleph", 1);
        await session.AddLibBook(3, "To remove", 1);
        await session.RetitleLibBook(1, "Ficciones");
        await session.RemoveLibBook(3);

        var authors = await session.LibAuthors().ToListAsync();
        var books = await session.LibBooksOf("Borges").ToListAsync();

        var stored = await harness.RowsAsync(
            $"SELECT DISTINCT b.author_id, a.id FROM {book} b JOIN {author} a ON a.id = b.author_id"
        );

        return
        [
            .. authors.Select(x =>
                $"{x.Name}: {string.Join(", ", x.Books.Select(b => b.Title).Order(StringComparer.Ordinal))}"
            ),
            string.Join(", ", books.Select(x => $"{x.Title} by {x.Author}")),
            .. stored,
        ];
    }

    private static async Task<string> Refusal(Func<Task> write)
    {
        try
        {
            await write();

            return "accepted";
        }
        catch (System.Data.Common.DbException)
        {
            return "refused";
        }
    }
}
