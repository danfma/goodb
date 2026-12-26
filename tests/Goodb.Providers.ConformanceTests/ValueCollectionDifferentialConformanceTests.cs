using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Stash;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Random changes of a <c>Set</c>, a <c>List</c> and a <c>Map</c> of values (037), each made in the database and in the
/// collection of .NET that says what it means. After each one the row is read and compared.
/// </summary>
public sealed class ValueCollectionDifferentialConformanceTests
{
    private const int Changes = 300;

    // Few values, so that one is often there already, and each with a character that one of the transports escapes.
    private static readonly string[] Pool =
    [
        "",
        " ",
        "a",
        "A",
        "é",
        "e\u0301",
        "\"quoted\"",
        "it's",
        "back\\slash",
        "{a,b}",
        "[1]",
        "NULL",
        "null",
        "line\nbreak",
        "\t\u0001",
        "😀",
    ];

    [Test]
    [Arguments("postgres", 1)]
    [Arguments("postgres", 2)]
    [Arguments("sqlite", 1)]
    [Arguments("sqlite", 2)]
    public async Task Collections_change_as_those_of_dot_net_do(string provider, int seed)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShelf(1);
        await session.AddCrate(1, 1);

        var random = new Random(seed);
        var model = new CrateModel(new(StringComparer.Ordinal), [], new(StringComparer.Ordinal));

        for (var step = 0; step < Changes; step++)
        {
            var change = await Change(session, model, random);
            var crate = (await session.Crate(1).ToListAsync()).Single();

            await Assert
                .That(Written(crate.Tags, crate.Images, crate.Titles))
                .IsEqualTo(Written(model.Tags, model.Images, model.Titles))
                .Because($"seed {seed}, step {step}: {change}");

            var sought = Any(random);
            var found = (await session.CratesTagged(sought).ToListAsync()).Count;

            await Assert
                .That(found)
                .IsEqualTo(model.Tags.Contains(sought) ? 1 : 0)
                .Because($"seed {seed}, step {step}: a search after {change}");
        }
    }

    private static async Task<string> Change(ISession session, CrateModel model, Random random)
    {
        var one = Any(random);
        var many = Enumerable.Range(0, random.Next(4)).Select(_ => Any(random)).ToList();
        var set = many.ToHashSet(StringComparer.Ordinal);
        var entries = many.Distinct(StringComparer.Ordinal).ToDictionary(x => x, _ => Any(random));

        switch (random.Next(12))
        {
            case 0:
                await session.TagCrate(1, one);
                model.Tags.Add(one);

                return "tags += one";
            case 1:
                await session.TagCrateWith(1, set);
                model.Tags.UnionWith(set);

                return "tags += set";
            case 2:
                await session.UntagCrate(1, one);
                model.Tags.Remove(one);

                return "tags -= one";
            case 3:
                await session.UntagCrateOf(1, set);
                model.Tags.ExceptWith(set);

                return "tags -= set";
            case 4 when random.Next(4) == 0:
                await session.ReplaceTags(1, set);
                model.Tags.Clear();
                model.Tags.UnionWith(set);

                return "tags = set";
            case 4:
            case 5:
                await session.AddImage(1, one);
                model.Images.Add(one);

                return "images += one";
            case 6:
                await session.AddImages(1, many);
                model.Images.AddRange(many);

                return "images += list";
            case 7:
                await session.RemoveImage(1, one);
                model.Images.RemoveAll(x => x == one);

                return "images -= one";
            case 8:
                await session.RemoveImages(1, many);
                model.Images.RemoveAll(set.Contains);

                return "images -= list";
            case 9:
                var value = Any(random);
                await session.TitleCrate(1, one, value);
                model.Titles[one] = value;

                return "titles[key] = value";
            case 10:
                await session.UntitleCrate(1, one);
                model.Titles.Remove(one);

                return "titles -= key";
            default:
                if (random.Next(2) == 0)
                {
                    await session.ReplaceImages(1, many);
                    model.Images.Clear();
                    model.Images.AddRange(many);

                    return "images = list";
                }

                await session.ReplaceTitles(1, entries);
                model.Titles.Clear();

                foreach (var (key, title) in entries)
                {
                    model.Titles.Add(key, title);
                }

                return "titles = map";
        }
    }

    private static string Any(Random random) => Pool[random.Next(Pool.Length)];

    // A set and a map have no order to compare; a list has its own.
    private static string Written(
        IEnumerable<string> tags,
        IEnumerable<string> images,
        IEnumerable<KeyValuePair<string, string>> titles
    ) =>
        string.Join(
            " | ",
            Joined(tags.Order(StringComparer.Ordinal)),
            Joined(images),
            Joined(
                titles
                    .OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => $"{x.Key}\u0002{x.Value}")
            )
        );

    private static string Joined(IEnumerable<string> items) =>
        string.Concat(items.Select(x => $"<{x}>"));

    private sealed record CrateModel(
        HashSet<string> Tags,
        List<string> Images,
        Dictionary<string, string> Titles
    );
}
