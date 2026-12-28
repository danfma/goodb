using System.Security.Cryptography;
using System.Text;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Sessions;

// 031, "Data statements": the editor says what the build says of a data statement.
public sealed class MigrationDefaultTests
{
    private const string Schema = """
        module shop;

        function token(): String = "lower";

        entity Plan {
          id: Int @primary;
          code: String @default(token());
        }
        """;

    private const string Migration = """
        create module shop;
        create function token(): String = "lower";
        create entity Plan { id: Int @primary; code: String @default(token()); }
        insert Plan p { p.id = 1 }
        """;

    [Test]
    public async Task A_default_that_is_left_out_of_an_insert_is_not_a_diagnostic()
    {
        var project = new SampleProject();
        project.Save("migrations/0001_plans.goml", Migration);
        project.Save("migrations/migrations.lock", LockOf(Migration));
        await using var session = await EditorSession.Open(project);

        await session.OpenDocument("schema.goql", Schema);
        await session.OpenDocument("migrations/0001_plans.goml", Migration);

        var told = await session.Told();

        await Assert.That(told["migrations/0001_plans.goml"]).IsEqualTo(string.Empty);
    }

    // Without one the check stops at the lock, before it replays anything.
    private static string LockOf(string migration)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(migration));

        return "goodb-migrations 1 naming=snake_case\n"
            + $"plans sha256:{Convert.ToHexStringLower(digest)} 1\n";
    }
}
