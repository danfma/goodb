using System.Data.Common;
using Goodb.Providers.ConformanceTests.Schema.SharedWhole;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A reference that shares a whole reference with the key of its target (086, #144): the database takes no target of
/// another one.
/// </summary>
public sealed class SharedWholeReferenceConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_term_of_another_contract_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddContract(1, 1);
        await session.AddContract(1, 2);
        await session.AddTerm(1, 10, 1);
        await session.AddTerm(1, 20, 2);

        var added = await session.AddBill(1, 100, 1, 10);

        await Assert.That(added.Term?.Id).IsEqualTo(10);
        await Assert.That(async () => await session.AddBill(1, 101, 1, 20)).Throws<DbException>();
    }
}
