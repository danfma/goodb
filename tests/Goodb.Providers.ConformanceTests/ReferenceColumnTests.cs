using Goodb.Providers.ConformanceTests.Schema.Press;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 027: the column of a to-one reference under a name of its own.</summary>
public sealed class ReferenceColumnTests
{
    [Test]
    [Arguments("postgres", "CREATE SCHEMA press;", "press.")]
    [Arguments("sqlite", "", "")]
    public async Task Tables_created_by_hand_are_read_and_written_through_named_columns(
        string provider,
        string setup,
        string schema
    )
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);

        await harness.ExecuteAsync(
            $"""
            {setup}
            CREATE TABLE {schema}press_authors (author_key integer PRIMARY KEY, name text NOT NULL);
            CREATE TABLE {schema}press_desks (id integer PRIMARY KEY, label text NOT NULL);
            CREATE TABLE {schema}press_posts (id integer PRIMARY KEY, title text NOT NULL,
              author_ref integer NOT NULL REFERENCES {schema}press_authors (author_key),
              "DeskKey" integer REFERENCES {schema}press_desks (id));
            """
        );

        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddPressAuthor(1, "Borges");
        await session.AddPressAuthor(2, "Cortazar");
        await session.AddDesk(5, "fiction");
        await session.AddPost(1, "Ficciones", 1);
        await session.AddPost(2, "Rayuela", 1);
        await session.AddPost(3, "To remove", 1);
        var assigned = await session.AssignPost(2, 2, 5);
        await session.RemovePost(3);
        await session.AddAuthorAndPost(3, "Bioy", 4, "Morel");

        await Assert.That($"{assigned!.Writer.Id} {assigned.Desk?.Id}").IsEqualTo("2 5");

        var post = await session.PostById(1).ToListAsync();
        await Assert.That($"{post.Single().Writer.Id} {post.Single().Desk?.Id}").IsEqualTo("1 ");

        await Assert
            .That(
                (await session.PostsBy("Borges").ToListAsync()).Select(x => $"{x.Title} {x.Writer}")
            )
            .IsEquivalentTo(["Ficciones Borges"]);

        await Assert
            .That(
                (await session.PostShapes().ToListAsync()).Select(x =>
                    $"{x.Title} {x.Writer.Name} {x.Desk?.Label}"
                )
            )
            .IsEquivalentTo(["Ficciones Borges ", "Rayuela Cortazar fiction", "Morel Bioy "]);

        await Assert
            .That(
                (await session.AuthorShapes().ToListAsync()).Select(x =>
                    $"{x.Name}: {string.Join(",", x.Posts.Select(p => p.Title))}"
                )
            )
            .IsEquivalentTo(["Borges: Ficciones", "Cortazar: Rayuela", "Bioy: Morel"]);

        await Assert
            .That(
                await harness.RowsAsync(
                    $"""SELECT author_ref, coalesce("DeskKey", 0) FROM {schema}press_posts ORDER BY id"""
                )
            )
            .IsEquivalentTo(["1 0", "2 5", "3 0"]);
    }

    [Test]
    public async Task Schema_creation_names_the_columns_and_their_foreign_keys()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddPressAuthor(1, "Borges");
            await session.AddPost(1, "Ficciones", 1);

            return await harness.RowsAsync("SELECT author_ref FROM " + TableOfPosts(harness));
        });

        await Assert.That(postgres).IsEquivalentTo(["1"]);
        await Assert.That(sqlite).IsEquivalentTo(["1"]);

        await using var created = await ProviderHarness.CreateAsync("postgres");

        await Assert
            .That(
                await created.RowsAsync(
                    "SELECT conname FROM pg_constraint WHERE conrelid = 'press.press_posts'::regclass AND contype = 'f' ORDER BY 1"
                )
            )
            .IsEquivalentTo(["press_posts_DeskKey_fkey", "press_posts_author_ref_fkey"]);
    }

    [Test]
    public async Task Constraints_over_references_hold_on_their_columns()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddPressAuthor(1, "Borges");
            await session.AddPressAuthor(5, "Bioy");
            await session.AddDesk(5, "fiction");
            await session.AddPost(1, "Ficciones", 1);

            return
            [
                await Refusal(async () => await session.AddPost(2, "Ficciones", 1)),
                await Refusal(async () => await session.AssignPost(1, 5, 5)),
                await Refusal(async () => await session.AssignPost(1, 1, 5)),
            ];
        });

        var expected = new[] { "refused", "refused", "accepted" };

        await Assert
            .That(postgres)
            .IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert
            .That(sqlite)
            .IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching);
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

    private static string TableOfPosts(ProviderHarness harness) =>
        harness.ConnectionString.Contains("Mode=Memory", StringComparison.Ordinal)
            ? "press_posts"
            : "press.press_posts";
}
