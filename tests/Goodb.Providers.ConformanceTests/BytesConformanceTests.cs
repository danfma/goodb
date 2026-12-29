using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Attachments;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>054: what <c>Bytes</c> holds, finds and refuses, on both databases.</summary>
public sealed class BytesConformanceTests
{
    // Zero bytes, the two ends of a byte and a text that is not one in the middle of them.
    private static readonly byte[] Edges = [0x00, 0xFF, 0x00, 0x22, 0x5C, 0x80, 0xFF, 0x00];

    private static readonly byte[] Empty = [];

    private static readonly byte[] Large = LargeValue();

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_entity_gives_back_every_byte_of_every_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        foreach (var (id, content) in ((int, byte[])[])[(1, Edges), (2, Empty), (3, Large)])
        {
            var entity = await session.GetAsync(new AttachmentKey(id));

            await Assert.That(entity!.Content.SequenceEqual(content)).IsTrue();
        }

        await Assert.That((await session.GetAsync(new AttachmentKey(1)))!.Preview).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_empty_value_is_not_a_missing_one(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        await session.ReplacePreview(2, Empty);

        var emptied = await session.GetAsync(new AttachmentKey(2));
        var absent = await session.AttachmentsWithoutPreview().ToListAsync();
        var sizes = await session.AttachmentSizes().ToListAsync();
        var found = await session.AttachmentsOfPreview(Empty).ToListAsync();

        await Assert.That(emptied!.Preview).IsNotNull();
        await Assert.That(emptied.Preview!.Length).IsEqualTo(0);
        await Assert.That(absent.Select(x => x.Id)).IsEquivalentTo([1, 3]);
        await Assert.That(sizes.Select(x => x.Preview)).IsEquivalentTo((int?[])[null, 0, null]);

        await Assert
            .That(sizes.Select(x => x.Content))
            .IsEquivalentTo([Edges.Length, 0, Large.Length]);

        await Assert.That(found.Single().Id).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Equality_and_in_compare_the_content_in_the_database(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        // Arrays of their own, which only their content can find.
        var equal = await session.AttachmentsOfContent([.. Large]).ToListAsync();
        var empty = await session.AttachmentsOfContent([]).ToListAsync();
        var different = await session.AttachmentsWithoutContent([.. Edges]).ToListAsync();

        var shorter = await session
            .AttachmentsOfContent(Edges.AsSpan(0, Edges.Length - 1).ToArray())
            .ToListAsync();

        var listed = await session
            .AttachmentsIn([
                [.. Digest(1)],
                [.. Digest(3)],
            ])
            .ToListAsync();

        var unlisted = await session
            .AttachmentsNotIn([
                [.. Digest(1)],
            ])
            .ToListAsync();

        var none = await session.AttachmentsIn([]).ToListAsync();

        var emptyListed = await session.AttachmentsIn([Empty]).ToListAsync();
        var twins = await session.AttachmentTwins(3).ToListAsync();

        await Assert.That(equal.Single().Id).IsEqualTo(3);
        await Assert.That(empty.Single().Id).IsEqualTo(2);
        await Assert.That(different.Select(x => x.Id)).IsEquivalentTo([2, 3]);
        await Assert.That(shorter).IsEmpty();
        await Assert.That(listed.Select(x => x.Id)).IsEquivalentTo([1, 3]);
        await Assert.That(unlisted.Select(x => x.Id)).IsEquivalentTo([2, 3]);
        await Assert.That(none).IsEmpty();
        await Assert.That(emptyListed).IsEmpty();
        await Assert.That(twins.Single().Id).IsEqualTo(3);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Projections_returning_and_records_of_the_user_hold_the_bytes(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        var replaced = await session.ReplacePreview(1, Edges);
        var returned = await session.ReturnedPreview(3, Large);
        var pairs = await session.AttachmentBytes().ToListAsync();
        var contents = await session.AttachmentContents().ToListAsync();

        var coalesced = await session
            .AttachmentPreviewsOr(Edges.AsSpan(0, 2).ToArray())
            .ToListAsync();

        var records = await session.AttachmentRecords().ToListAsync();

        var sizes = await session.DistinctPreviews().ToListAsync();

        await Assert.That(replaced!.Preview!.SequenceEqual(Edges)).IsTrue();
        await Assert.That(returned!.Preview!.SequenceEqual(Large)).IsTrue();
        await Assert.That(pairs[0].Content.SequenceEqual(Edges)).IsTrue();
        await Assert.That(pairs[1].Preview).IsNull();
        await Assert.That(contents[2].Content.SequenceEqual(Large)).IsTrue();
        await Assert.That(coalesced[1].Value!.SequenceEqual(Edges.AsSpan(0, 2).ToArray())).IsTrue();
        await Assert.That(coalesced[2].Value!.SequenceEqual(Large)).IsTrue();
        await Assert.That(records[0].Preview!.SequenceEqual(Edges)).IsTrue();
        await Assert.That(records[1].Preview).IsNull();

        await Assert
            .That(sizes.Select(x => x.Size))
            .IsEquivalentTo((int?[])[Edges.Length, Large.Length]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_collection_of_a_shape_holds_the_bytes_the_empty_and_the_missing(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);
        await session.SealFolder(1, Edges);
        await session.ReplacePreview(2, Empty);
        await session.ReplacePreview(3, Large);
        await session.AddPage(1, 1, 1, Large);
        await session.AddPage(2, 1, 2, Empty);
        await session.SetThumbnail(2, Empty);

        var folder = (await session.FolderContents(1).ToListAsync()).Single();
        var pages = await session.PagesWithFolder().ToListAsync();
        var attachments = folder.Attachments.OrderBy(x => x.Id).ToList();
        var previews = folder.Previews.ToList();

        await Assert.That(folder.Seal!.SequenceEqual(Edges)).IsTrue();
        await Assert.That(attachments[0].Content.SequenceEqual(Edges)).IsTrue();
        await Assert.That(attachments[0].Preview).IsNull();
        await Assert.That(attachments[1].Content.Length).IsEqualTo(0);
        await Assert.That(attachments[1].Preview!.Length).IsEqualTo(0);
        await Assert.That(attachments[2].Content.SequenceEqual(Large)).IsTrue();
        await Assert.That(folder.Pages[0].Image.SequenceEqual(Large)).IsTrue();
        await Assert.That(folder.Pages[0].Thumbnail).IsNull();
        await Assert.That(folder.Pages[1].Image.Length).IsEqualTo(0);
        await Assert.That(folder.Pages[1].Thumbnail!.Length).IsEqualTo(0);
        await Assert.That(previews[0]).IsNull();
        await Assert.That(previews[1]!.Length).IsEqualTo(0);
        await Assert.That(previews[2]!.SequenceEqual(Large)).IsTrue();
        await Assert.That(folder.Contents[0].SequenceEqual(Edges)).IsTrue();
        await Assert.That(pages[0].Folder.Seal!.SequenceEqual(Edges)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Unique_and_the_lengths_count_bytes(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await Fill(session);

        // Two bytes that are one character of a text.
        await session.SetCode(1, [0xC3, 0xA9]);
        await session.SetTag(1, [1, 2, 3]);
        await session.PutAttachment(99, 1, Edges, Digest(2));

        await Assert
            .That((await session.GetAsync(new AttachmentKey(2)))!.Content.SequenceEqual(Edges))
            .IsTrue();

        await Assert.That(await session.GetAsync(new AttachmentKey(99))).IsNull();

        await Assert.That(async () => await session.SetCode(1, [1])).Throws<DbException>();
        await Assert.That(async () => await session.SetCode(1, [1, 2, 3])).Throws<DbException>();
        await Assert.That(async () => await session.SetTag(1, [])).Throws<DbException>();
        await Assert.That(async () => await session.SetTag(1, [1, 2, 3, 4])).Throws<DbException>();

        await Assert
            .That(async () => await session.AddAttachment(50, 1, Edges, Digest(1)))
            .Throws<DbException>();

        await Assert
            .That(async () => await session.AddAttachment(51, 1, Edges, new byte[65]))
            .Throws<DbException>();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_of_a_map_comes_with_its_bytes_inside_a_collection(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddFolder(1);
        await session.AddPage(1, 1, 1, Edges);
        await session.AddPage(2, 1, 2, Edges);
        await session.AddScan(1, "front", Digest(1));

        var folder = (await session.FolderScans(1, "front").ToListAsync()).Single();

        await Assert.That(folder.Pages[0].Scan!.Image.SequenceEqual(Digest(1))).IsTrue();
        await Assert.That(folder.Pages[1].Scan).IsNull();
    }

    private static async Task Fill(ISession session)
    {
        await session.AddFolder(1);
        await session.AddAttachment(1, 1, Edges, Digest(1));
        await session.AddAttachment(2, 1, Empty, Digest(2));
        await session.AddAttachment(3, 1, Large, Digest(3));
    }

    private static byte[] Digest(byte of) => [0x00, of, 0xFF];

    private static byte[] LargeValue()
    {
        var value = new byte[5 * 1024 * 1024];
        new Random(54).NextBytes(value);
        value[0] = 0x00;
        value[1] = 0xFF;
        value[^1] = 0x00;

        return value;
    }
}
