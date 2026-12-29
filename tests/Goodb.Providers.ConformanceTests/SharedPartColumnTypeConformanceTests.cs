using Goodb.Providers.ConformanceTests.Schema.SharedParts;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A reference whose shared part has a column type (040, 044): each of its columns takes the type of its own column.
/// </summary>
public sealed class SharedPartColumnTypeConformanceTests
{
    private static readonly Guid School = Guid.Parse("0a000000-0000-4000-8000-00000000000a");

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_own_column_of_a_reference_keeps_its_type_beside_a_shared_one(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddStudent(School, 1, "Ada");
        await session.AddStudent(School, 2, "Grace");

        var added = await session.AddEnrolment(10, School, 1);

        await Assert.That(added.Student?.Id).IsEqualTo(1);
        await Assert.That(await session.Enrol(10, 2)).IsEqualTo(1);
        await Assert.That(await session.EnrolLiterally(10)).IsEqualTo(1);

        await session.EnrolOrMove(10, School, 1);
        await session.EnrolOrMove(11, School, 1);

        var enrolled = await session.EnrolmentsOf(1).ToListAsync();

        await Assert
            .That(string.Join(", ", enrolled.Select(x => $"{x.Id} {x.Student?.Name}")))
            .IsEqualTo("10 Ada, 11 Ada");
    }
}
