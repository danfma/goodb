using System;
using System.Collections.Generic;
using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes for forced policies (<c>force: true</c>, 082).</summary>
public sealed class CreateForcePolicyTests
{
    private const string Session = "module app; session tenant_id: Uuid;";

    private const string Member = "tenant_id: Uuid @default(session::tenant_id);";

    private const string Unforced = "postgres::policy(tenant_id == session::tenant_id)";

    private const string Forced = "postgres::policy(tenant_id == session::tenant_id, force: true)";

    [Test]
    public async Task First_migration_writes_force_true()
    {
        var text = First(Forced);

        await Assert.That(text).Contains($"{Forced};");
    }

    [Test]
    public async Task Gaining_force_writes_active_alter_entity()
    {
        var text = Schemas.Created([First(Unforced)], Schema(Forced));

        await Assert.That(Running(text)).Contains($"remove {Unforced};");
        await Assert.That(Running(text)).Contains($"add {Forced};");
    }

    [Test]
    public async Task Losing_force_is_left_commented_to_be_decided()
    {
        var text = Schemas.Created([First(Forced)], Schema(Unforced));

        await Assert.That(Lines(text)).Contains($"// remove {Forced};");
        await Assert.That(Lines(text)).Contains($"// add {Unforced};");

        await Assert
            .That(Running(text).Any(x => x.Contains("remove") || x.Contains("add")))
            .IsFalse();
    }

    [Test]
    public async Task Inherited_force_from_abstract_parent_is_written_on_child_entity()
    {
        const string schema = """
            module app;
            session tenant_id: Uuid;

            abstract entity Owned {
                tenant_id: Uuid @default(session::tenant_id);

                rules {
                  postgres::policy(tenant_id == session::tenant_id, force: true);
                }
            }

            entity Venue extending Owned {
                id: Int @primary;
            }
            """;

        var text = Schemas.Created([], schema);

        await Assert.That(text).Contains($"{Forced};");
    }

    private static string Schema(string rule) =>
        $"{Session} entity Venue {{ id: Int @primary; {Member} rules {{ {rule}; }} }}";

    private static string First(string annotation) => Schemas.Created([], Schema(annotation));

    private static string[] Lines(string text) => [.. text.Split('\n').Select(x => x.Trim())];

    private static IEnumerable<string> Running(string text) =>
        Lines(text).Where(x => !x.StartsWith("//", StringComparison.Ordinal));
}
