using Goodb.UserTypes.Domain;
using Goodb.UserTypes.Persistence.Vault;

namespace Goodb.Providers.ConformanceTests;

/// <summary>045 and 054: a type of the user whose base is <c>Bytes</c>, each way in and out of both databases.</summary>
public sealed class UserBytesConformanceTests
{
    private static readonly Digest First = Digest.From([0, 1, 255]);
    private static readonly Digest Second = Digest.From([222, 173, 190, 239]);
    private static readonly Digest Empty = Digest.From([]);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_is_written_found_and_read(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var found = (await session.UploadByDigest(Second).ToListAsync()).Single();
        var listed = await session.UploadsOf([First, Second, Empty]).ToListAsync();

        await Assert.That(found.Id).IsEqualTo(2);
        await Assert.That(found.Digest).IsEqualTo(Second);
        await Assert.That(found.Previous).IsEqualTo(Empty);
        await Assert.That(listed.Select(x => x.Id).SequenceEqual([1, 2])).IsTrue();
        await Assert.That(listed[0].Previous).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_one_takes_the_fallback(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var rows = await session.PreviousOr(First).ToListAsync();

        await Assert.That(rows.Select(x => x.Digest).SequenceEqual([First, Empty])).IsTrue();
        await Assert.That(rows.Select(x => x.Size).SequenceEqual([3, 4])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_comes_in_a_collection_and_goes_from_a_step_to_the_next(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var changed = Digest.From([7]);

        await session.Succeed(1, 2, changed);

        var shelf = (await session.ShelfUploads(1).ToListAsync()).Single();
        var uploads = shelf.Uploads.OrderBy(x => x.Id).ToList();

        await Assert.That(uploads.Select(x => x.Digest).SequenceEqual([changed, Second])).IsTrue();
        await Assert.That(uploads[0].Previous).IsNull();
        await Assert.That(uploads[1].Previous).IsEqualTo(changed);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_comes_through_an_optional_reference_of_a_collection(string provider)
    {
        await using var harness = await SeededAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.ReplaceUpload(1, 2);

        var shelf = (await session.ShelfReplacements(1).ToListAsync()).Single();
        var uploads = shelf.Uploads.OrderBy(x => x.Id).ToList();

        await Assert.That(uploads[0].Replaced!.Digest).IsEqualTo(Second);
        await Assert.That(uploads[0].Replaced!.Previous).IsEqualTo(Empty);
        await Assert.That(uploads[1].Replaced).IsNull();
    }

    private static async Task<ProviderHarness> SeededAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);

        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddShelf(1);
        await session.AddUpload(1, First, 1);
        await session.AddUpload(2, Second, 1);
        await session.Follow(2, Empty);

        return harness;
    }
}
