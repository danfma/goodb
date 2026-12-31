using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

/// <summary>ORM032 for two foreign keys of one name in a history.</summary>
public sealed class ForeignKeyNameReplayTests
{
    private const string History =
        "create module app; create entity Student { id: Int @primary; serial: Int @unique }; "
        + "create entity Booking { id: Int @primary; n: Int; "
        + "a: Student by (id shared with n); b: Student by (serial shared with n) }";

    private const string OneKeyTwice =
        "create module app; create entity Student { id: Int @primary }; "
        + "create entity Booking { id: Int @primary; n: Int; "
        + "a: Student by (id shared with n); b: Student by (id shared with n) }";

    [Test]
    public async Task A_history_for_PostgreSQL_alone_cannot_hold_them()
    {
        var said = Replayed.Said(Replayed.Run(TargetDatabase.PostgreSql, History));

        await Assert.That(said).StartsWith("ORM032 0001(");
        await Assert.That(said).Contains("'Booking.a'");
        await Assert.That(said).Contains("'Booking.b'");
    }

    // SQLite takes both, so a history that was applied there stays readable.
    [Test]
    public async Task A_history_for_both_databases_may_hold_them()
    {
        var said = Replayed.Said(Replayed.Run(History));

        await Assert.That(said).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_history_for_PostgreSQL_alone_cannot_hold_one_key_twice()
    {
        var said = Replayed.Said(Replayed.Run(TargetDatabase.PostgreSql, OneKeyTwice));

        await Assert.That(said).StartsWith("ORM032 0001(");
        await Assert.That(said).Contains("for 'a' and for 'b'");
    }

    [Test]
    public async Task A_history_for_both_databases_may_hold_one_key_twice()
    {
        var said = Replayed.Said(Replayed.Run(OneKeyTwice));

        await Assert.That(said).IsEqualTo(string.Empty);
    }
}
