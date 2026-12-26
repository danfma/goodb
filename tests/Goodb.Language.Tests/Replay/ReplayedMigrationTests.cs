using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Language.Tests.Replay;

// A replay that a warning stopped would leave the migrations after it without SQL, and apply would record them.
public sealed class ReplayedMigrationTests
{
    private static readonly LocationInfo Place = new("migrations/0001_one.goml", default, default);

    [Test]
    public async Task A_warning_refuses_nothing()
    {
        var migration = Migration();

        var isRefused = migration.RefuseForEach(
            [Problem(DiagnosticDescriptors.AsciiOnlyCase)],
            Place
        );

        await Assert.That(isRefused).IsFalse();
        await Assert.That(migration.IsRefused).IsFalse();
        await Assert.That(migration.Diagnostics.Count).IsEqualTo(1);
    }

    [Test]
    public async Task An_error_beside_a_warning_refuses()
    {
        var migration = Migration();

        var isRefused = migration.RefuseForEach(
            [
                Problem(DiagnosticDescriptors.AsciiOnlyCase),
                Problem(DiagnosticDescriptors.StatementDoesNotFit),
            ],
            Place
        );

        await Assert.That(isRefused).IsTrue();
        await Assert.That(migration.IsRefused).IsTrue();
    }

    private static ReplayedMigration Migration() =>
        new(new ReplayedDatabase(NamingConvention.SnakeCase), "migrations/0001_one.goml");

    private static DiagnosticInfo Problem(DiagnosticDescriptor descriptor) =>
        new(descriptor, Location: null, new EquatableArray<string>(["it"]));
}
