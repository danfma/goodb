using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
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
        var replay = MigrationReplay.Run(
            [
                MigrationParser.Parse(
                    "0001_m1.goml",
                    "create module goodb;\ncreate entity A { id: Int @primary; }\ntodo;\n"
                ),
            ],
            NamingConvention.SnakeCase
        );

        var problems = HistorySchemaRule.Problems(replay, NamingConvention.SnakeCase).ToList();

        await Assert.That(problems.Select(x => x.Descriptor.Id)).Contains("ORM236");
    }
}
