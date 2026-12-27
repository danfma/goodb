using System.Data.Common;
using Goodb.Providers.ConformanceTests.Schema.WholeKeys;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>An upsert whose conflict key holds a whole primary key and more (023).</summary>
public sealed class WholeKeyUpsertConformanceTests
{
    // SQLITE_CONSTRAINT_PRIMARYKEY.
    private const int PrimaryKeyViolation = 1555;

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_row_of_the_key_is_updated_or_kept(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(await session.PutBooking(1, 10, "new")).IsEqualTo("new");
        await Assert.That(await session.PutBooking(1, 10, "changed")).IsEqualTo("changed");
        await Assert.That(await session.KeepBooking(1, 10, "lost")).IsNull();
        await Assert.That(await session.KeepBooking(1, 11, "kept")).IsNotNull();
        await Assert.That(await session.KeepVoucher(1, 10, "a")).IsNotNull();
        await Assert.That(await session.KeepVoucher(1, 10, "a")).IsNull();

        var rows = await session.Bookings().ToListAsync();

        await Assert
            .That(string.Join(", ", rows.Select(x => $"{x.Id} {x.TenantId} {x.Note}")))
            .IsEqualTo("10 1 changed, 11 1 kept");
    }

    // The primary key is taken by a row of another key: the database refuses the row, and no row changes.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_primary_key_of_another_row_of_the_key_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.PutBooking(1, 10, "mine");
        await session.KeepVoucher(1, 10, "a");
        await session.KeepLooseVoucher(11, "a");

        await Assert
            .That(async () => await session.PutBooking(2, 10, "theirs"))
            .Throws<DbException>();

        await Assert
            .That(async () => await session.KeepBooking(2, 10, "theirs"))
            .Throws<DbException>();

        await Assert
            .That(async () => await session.KeepVoucher(1, 10, "b"))
            .Throws<DbException>();

        // A missing value equals nothing, itself included.
        await Assert
            .That(async () => await session.KeepLooseVoucher(11, "a"))
            .Throws<DbException>();

        // As the database itself refuses a primary key that is taken.
        if (provider == "sqlite")
        {
            var refused = await Assert
                .That(async () => await session.PutBooking(2, 10, "theirs"))
                .Throws<SqliteException>();

            await Assert.That(refused!.SqliteExtendedErrorCode).IsEqualTo(PrimaryKeyViolation);
        }

        var rows = await session.Bookings().ToListAsync();

        await Assert
            .That(string.Join(", ", rows.Select(x => $"{x.Id} {x.TenantId} {x.Note}")))
            .IsEqualTo("10 1 mine");
    }
}
