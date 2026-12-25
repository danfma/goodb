using Goodb.Abstractions.Querying;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Core.Tests;

/// <summary>
/// The result of a <c>Set</c> (034): each member of <see cref="IReadOnlySet{T}"/> answers as a <see cref="HashSet{T}"/>
/// with the same comparer does.
/// </summary>
public sealed class KeyedSetTests
{
    private static readonly string[] Names =
    [
        "a",
        "b",
        "c",
        "d",
        "e",
        "f",
        "g",
        "h",
        "i",
        "j",
        "k",
    ];

    // Sizes on both sides of the limit under which a set is searched without an index.
    public static IEnumerable<int> Sizes() => [0, 1, 3, 8, 9, 20];

    [Test]
    [MethodDataSource(nameof(Sizes))]
    public async Task Every_member_answers_as_a_hash_set_of_the_same_comparer(int size)
    {
        var elements = Notes(size);
        var reference = new HashSet<Note>(elements, ById.Instance);

        foreach (var other in Others(size))
        {
            var others = other.ToList();

            await Assert
                .That(Set(elements).IsSubsetOf(Lazily(others)))
                .IsEqualTo(reference.IsSubsetOf(others));
            await Assert
                .That(Set(elements).IsSupersetOf(Lazily(others)))
                .IsEqualTo(reference.IsSupersetOf(others));
            await Assert
                .That(Set(elements).IsProperSubsetOf(Lazily(others)))
                .IsEqualTo(reference.IsProperSubsetOf(others));
            await Assert
                .That(Set(elements).IsProperSupersetOf(Lazily(others)))
                .IsEqualTo(reference.IsProperSupersetOf(others));
            await Assert
                .That(Set(elements).Overlaps(Lazily(others)))
                .IsEqualTo(reference.Overlaps(others));
            await Assert
                .That(Set(elements).SetEquals(Lazily(others)))
                .IsEqualTo(reference.SetEquals(others));
        }

        for (var id = 0; id < size + 2; id++)
        {
            var probe = new Note(id, "another text");

            await Assert.That(Set(elements).Contains(probe)).IsEqualTo(reference.Contains(probe));
        }
    }

    [Test]
    [MethodDataSource(nameof(Sizes))]
    public async Task A_set_compared_with_itself_or_another_of_its_kind(int size)
    {
        var set = Set(Notes(size));
        var same = Set(Notes(size));
        var reference = new HashSet<Note>(Notes(size), ById.Instance);

        foreach (var other in new[] { set, same })
        {
            await Assert.That(set.IsSubsetOf(other)).IsEqualTo(reference.IsSubsetOf(reference));
            await Assert.That(set.IsSupersetOf(other)).IsEqualTo(reference.IsSupersetOf(reference));
            await Assert.That(set.IsProperSubsetOf(other)).IsFalse();
            await Assert.That(set.IsProperSupersetOf(other)).IsFalse();
            await Assert.That(set.SetEquals(other)).IsTrue();
            await Assert.That(set.Overlaps(other)).IsEqualTo(size > 0);
        }
    }

    // Another text makes no other element, and one text two ids makes two.
    [Test]
    public async Task Elements_are_compared_by_their_key_and_by_nothing_else()
    {
        var set = Set([new Note(1, "same"), new Note(2, "same")]);

        await Assert.That(set.Count).IsEqualTo(2);
        await Assert.That(set.Contains(new Note(1, "other"))).IsTrue();
        await Assert.That(set.Contains(new Note(3, "same"))).IsFalse();
    }

    [Test]
    [Arguments(2)]
    [Arguments(12)]
    public async Task Two_elements_of_one_key_are_both_enumerated_and_counted(int others)
    {
        Note[] elements = [new(100, "first"), new(100, "second"), .. Notes(others)];
        var set = Set(elements);
        var reference = new HashSet<Note>(elements, ById.Instance);

        await Assert.That(set.Count).IsEqualTo(others + 2);
        await Assert.That(set.SequenceEqual(elements)).IsTrue();
        await Assert.That(set.Contains(new Note(100, "third"))).IsTrue();
        await Assert.That(set.SetEquals(reference)).IsTrue();
        await Assert.That(set.IsSubsetOf(reference)).IsTrue();
        await Assert.That(set.IsProperSubsetOf(reference)).IsFalse();
        await Assert.That(set.IsProperSupersetOf(reference)).IsFalse();
    }

    [Test]
    public async Task It_enumerates_in_the_order_of_the_array()
    {
        var elements = Notes(20).Reverse().ToArray();

        await Assert.That(Set(elements).SequenceEqual(elements)).IsTrue();
        await Assert
            .That(
                ((System.Collections.IEnumerable)Set(elements)).Cast<Note>().SequenceEqual(elements)
            )
            .IsTrue();
    }

    [Test]
    public async Task The_index_is_built_by_the_first_search_and_not_before()
    {
        var comparer = new Counting();
        var set = new KeyedSet<Note>(Notes(100), comparer);

        _ = set.Count;
        _ = set.ToList();

        await Assert.That(comparer.Hashed).IsEqualTo(0);

        set.Contains(new Note(5, ""));
        var built = comparer.Hashed;
        set.Contains(new Note(6, ""));

        await Assert.That(built).IsGreaterThanOrEqualTo(100);
        await Assert.That(comparer.Hashed).IsEqualTo(built + 1);
    }

    [Test]
    public async Task A_small_set_is_searched_without_an_index()
    {
        var comparer = new Counting();
        var set = new KeyedSet<Note>(Notes(8), comparer);

        await Assert.That(set.Contains(new Note(7, ""))).IsTrue();
        await Assert.That(comparer.Hashed).IsEqualTo(0);
    }

    [Test]
    public async Task Threads_that_search_at_once_all_find()
    {
        for (var round = 0; round < 50; round++)
        {
            var set = Set(Notes(200));

            var found = await Task.WhenAll(
                Enumerable
                    .Range(0, 8)
                    .Select(i => Task.Run(() => set.Contains(new Note(i * 20, ""))))
            );

            await Assert.That(found.All(x => x)).IsTrue();
        }
    }

    private static KeyedSet<Note> Set(Note[] elements) => new(elements, ById.Instance);

    private static Note[] Notes(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new Note(i, Names[i % 3]))];

    // Empty, itself, parts, more, strangers and repeated elements.
    private static IEnumerable<IEnumerable<Note>> Others(int size)
    {
        var all = Notes(size);
        var stranger = new Note(1000, "a");

        yield return [];
        yield return all;
        yield return [.. all, .. all];
        yield return all.Take(size / 2);
        yield return [.. all, stranger];
        yield return [.. all.Take(size / 2), stranger, stranger];
        yield return [stranger];
        yield return [.. all.Skip(1), .. all.Skip(1)];
        yield return new HashSet<Note>(all, ById.Instance);
    }

    // Not a collection, so that no shortcut by its count is taken.
    private static IEnumerable<Note> Lazily(IEnumerable<Note> notes)
    {
        foreach (var note in notes)
        {
            yield return note;
        }
    }

    private sealed record Note(int Id, string Text);

    private class ById : IEqualityComparer<Note>
    {
        public static readonly ById Instance = new();

        public bool Equals(Note? x, Note? y) => x?.Id == y?.Id;

        public virtual int GetHashCode(Note note) => note.Id;
    }

    private sealed class Counting : ById
    {
        public int Hashed { get; private set; }

        public override int GetHashCode(Note note)
        {
            Hashed++;

            return note.Id;
        }
    }
}
