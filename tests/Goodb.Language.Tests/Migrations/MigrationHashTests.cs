using System.Threading.Tasks;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Migrations;

// The identity of a migration: the same on every checkout of it.
public sealed class MigrationHashTests
{
    private const string Migration = "module app;\nkeep entity Coupon;\n";

    // Fixed values, so that another way of hashing, which would change the identity of every file, does not pass.
    [Test]
    [Arguments("", "sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [Arguments("abc", "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    public async Task Is_the_sha_256_of_the_text(string text, string hash)
    {
        await Assert.That(MigrationHash.Of(text).Value).IsEqualTo(hash);
    }

    [Test]
    [Arguments("module app;\r\nkeep entity Coupon;\r\n")]
    [Arguments("\uFEFFmodule app;\nkeep entity Coupon;\n")]
    [Arguments("\uFEFFmodule app;\r\nkeep entity Coupon;\r\n")]
    public async Task Leaves_out_the_byte_order_mark_and_the_line_ends_of_a_system(string text)
    {
        await Assert.That(MigrationHash.Of(text)).IsEqualTo(MigrationHash.Of(Migration));
    }

    [Test]
    public async Task Is_that_of_an_empty_file_for_a_byte_order_mark_alone()
    {
        await Assert.That(MigrationHash.Of("\uFEFF")).IsEqualTo(MigrationHash.Of(string.Empty));
    }

    [Test]
    [Arguments("module app;\nkeep entity Coupon;")]
    [Arguments("module app;\n# why\nkeep entity Coupon;\n")]
    [Arguments("module app;\rkeep entity Coupon;\r")]
    [Arguments("module app;\n\uFEFFkeep entity Coupon;\n")]
    public async Task Counts_everything_else(string text)
    {
        await Assert.That(MigrationHash.Of(text)).IsNotEqualTo(MigrationHash.Of(Migration));
    }
}
