using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// The schema of the history of migrations is no module's (031, "History of a database").
public sealed class HistorySchemaRuleTests
{
    [Test]
    public async Task A_change_that_is_left_to_decide_does_not_hide_the_rule()
    {
        var replay = Replayed.Run(
            "create module goodb;\ncreate entity A { @primary id: Int; }\ntodo;\n"
        );

        await Assert.That(replay.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM236");
    }
}
