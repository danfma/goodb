using System.Linq;
using System.Threading.Tasks;
using Goodb.Language.Tests.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Migrations;

/// <summary>Feature 089: reading a value inside a <c>Json</c> is refused in migrations.</summary>
public sealed class MigrationJsonValueTests
{
    private const string Schema = """
        create module app;
        create entity Event {
          id: Int @primary;
          payload: Json;
          city: String?;
        }
        """;

    [Test]
    [Arguments(
        "module app;\nupdate Event e where e.payload[\"city\"] as String == \"SP\" set { e.city = \"SP\" }"
    )]
    [Arguments(
        "module app;\nupdate Event e where e.id == 1 set { e.city = e.payload[\"city\"] as String }"
    )]
    [Arguments("module app;\ndelete Event e where e.payload[\"active\"] as Bool == true;")]
    public async Task Data_statement_refuses_json_value_read(string migration)
    {
        var result = Replayed.Run(Schema, migration);
        var diagnostics = result.Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM239");
        await Assert.That(diagnostics.Any(x => x.Message.Contains("migration"))).IsTrue();
    }

    [Test]
    [Arguments(
        "create module app; create entity Bad { id: Int @primary; payload: Json; rules { check(payload[\"total\"] as Decimal > 0); } }"
    )]
    [Arguments(
        "create module app; create session tenant: String; create entity Bad { id: Int @primary; payload: Json; rules { postgres::policy(payload[\"tenant\"] as String == session::tenant); } }"
    )]
    [Arguments(
        "create module app; create entity Bad { id: Int @primary; payload: Json; rules { index(id, where: payload[\"active\"] as Bool == true); } }"
    )]
    [Arguments(
        "create module app; create entity Bad { id: Int @primary; payload: Json; rules { index(payload[\"city\"] as String); } }"
    )]
    [Arguments(
        "create module app; create entity Bad { id: Int @primary; payload: Json; city: String? @default(payload[\"city\"] as String); }"
    )]
    public async Task Schema_statements_in_migrations_refuse_json_value_read_with_ORM674(
        string migration
    )
    {
        var result = Replayed.Run(migration);
        var diagnostics = result.Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM674");
    }
}
