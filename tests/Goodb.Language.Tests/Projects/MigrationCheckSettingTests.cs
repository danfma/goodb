using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Projects;

// The value of GoodbMigrationChecks, which the generator and the language server read alike.
public sealed class MigrationCheckSettingTests
{
    [Test]
    [Arguments(null, true)]
    [Arguments("", true)]
    [Arguments("true", true)]
    [Arguments("false", false)]
    [Arguments(" False ", false)]
    [Arguments("no", true)]
    public async Task Only_false_turns_the_checks_off(string? written, bool asked) =>
        await Assert.That(MigrationCheckSetting.Parse(written)).IsEqualTo(asked);
}
