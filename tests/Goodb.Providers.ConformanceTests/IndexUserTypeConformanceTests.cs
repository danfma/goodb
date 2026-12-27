using Goodb.Abstractions.Sessions;
using Goodb.UserTypes.Domain;
using Goodb.UserTypes.Persistence.Accounts;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A partial unique index over a member of a C# type of the user (045, 063), on both databases.</summary>
public sealed class IndexUserTypeConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_on_conflict_finds_the_index_over_a_type_of_the_user(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var holder = UserId.From(7);

        var first = await session.TakePass(holder, "first");
        var repeated = await session.TakePass(holder, "second");
        var put = await session.PutPass(holder, "third");
        await session.RetirePasses(holder);
        var after = await session.TakePass(holder, "fourth");

        var passes = new List<(UserId Holder, string Note, int Retired)>();

        await foreach (var pass in session.PassesOf(holder))
        {
            passes.Add((pass.Holder, pass.Note, pass.Retired));
        }

        await Assert.That(first).IsNotNull();
        await Assert.That(repeated).IsNull();
        await Assert.That(put).IsEqualTo(holder);
        await Assert.That(after).IsNotNull();

        await Assert
            .That(passes.SequenceEqual([(holder, "third", 1), (holder, "fourth", 0)]))
            .IsTrue();
    }
}
