using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>A function that gives nothing (110), which nothing of a schema calls.</summary>
public sealed class CreateFunctionWithoutResultTests
{
    [Test]
    public async Task It_is_written_by_no_migration()
    {
        const string item = "module app; entity Item { id: Int @primary }";
        const string function = "\nfunction lock_key(key: Long) = \"pg_advisory_xact_lock\"";

        var without = Created([], item);
        var with = Created([], item + function);

        await Assert.That(with).IsEqualTo(without);
        await Assert.That(with).DoesNotContain("function");
    }
}
