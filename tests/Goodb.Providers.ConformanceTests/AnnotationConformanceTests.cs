using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Billing;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 028: what annotations declare is enforced by the real database.</summary>
public sealed class AnnotationConformanceTests
{
    private static readonly DateOnly Issued = new(2026, 1, 1);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_of_a_reference_and_a_member_keys_the_lines_of_an_invoice(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddInvoice(session);

        await session.AddInvoiceLine(1, 1, "first");
        await session.AddInvoiceLine(1, 2, "second");

        await Assert
            .That(async () => await session.AddInvoiceLine(1, 1, "again"))
            .ThrowsException();

        await Assert
            .That(async () => await session.AddInvoiceLine(9, 1, "of no invoice"))
            .ThrowsException();

        var lines = await session.LinesOf(1).ToListAsync();

        await Assert
            .That(lines.Select(x => $"{x.Invoice.Number}/{x.Position} {x.Description}"))
            .IsEquivalentTo(["7/1 first", "7/2 second"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_annotated_constraint_refuses_what_breaks_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddInvoice(session);
        var later = Issued.AddDays(1);

        // unique(name:), max_length, unique(customer, number), check(…, name:) and min of the scalar.
        await Assert
            .That(async () => await session.AddCustomer(2, "Other", "a@b"))
            .ThrowsException();

        await Assert
            .That(async () => await session.AddCustomer(3, new string('x', 121), "c@d"))
            .ThrowsException();

        await Assert
            .That(async () => await session.AddInvoice(2, 7, Issued, later, 1, 1m))
            .ThrowsException();

        await Assert
            .That(async () => await session.AddInvoice(3, 8, later, Issued, 1, 1m))
            .ThrowsException();

        await Assert
            .That(async () => await session.AddInvoice(4, 9, Issued, later, 1, -1m))
            .ThrowsException();

        await Assert
            .That(await harness.RowsAsync("SELECT count(*) FROM tb_clientes"))
            .IsEquivalentTo(["1"]);
    }

    private static async Task AddInvoice(ISession session)
    {
        await session.AddCustomer(1, "Borges", "a@b");
        await session.AddInvoice(1, 7, Issued, Issued, 1, 10m);
    }
}
