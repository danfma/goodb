using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>ORM036 for a reference in a key says how to write the table, with the names of the schema.</summary>
public sealed class ReferenceKeyRefusalTests
{
    private const string Tenant =
        "entity Parent { tenant_id: Uuid; id: Uuid; rules { primary(tenant_id, id) } }";

    private const string Single = "entity Parent { id: Uuid @primary }";

    private const string Coded = "scalar Code extending Int\nentity Parent { code: Code @primary }";

    private const string Enrolled =
        "entity School { id: Uuid @primary }\n"
        + "entity Parent { school: School; number: Int; rules { primary(school, number) } }";

    private const string Head =
        "reference 'parent' cannot be the only member of the key of 'Child': ";

    [Test]
    [Arguments(
        Tenant,
        "tenant_id: Uuid; parent: Parent by (tenant_id shared, id); rules { primary(parent) }",
        Head
            + "declare 'parent_id: Uuid @primary' and write "
            + "'parent: Parent by (tenant_id shared, id shared with parent_id)', in place of the key over 'parent'",
        "tenant_id: Uuid; parent_id: Uuid @primary; parent: Parent by (tenant_id shared, id shared with parent_id)"
    )]
    [Arguments(
        Single,
        "parent: Parent; rules { primary(parent) }",
        Head
            + "declare 'parent_id: Uuid @primary' and write "
            + "'parent: Parent by (id shared with parent_id)', in place of the key over 'parent'",
        "parent_id: Uuid @primary; parent: Parent by (id shared with parent_id)"
    )]
    [Arguments(
        Tenant,
        "parent: Parent; rules { primary(parent) }",
        Head
            + "declare 'parent_tenant_id: Uuid', 'parent_id: Uuid' and "
            + "'rules { primary(parent_tenant_id, parent_id) }' and write "
            + "'parent: Parent by (tenant_id shared with parent_tenant_id, id shared with parent_id)', "
            + "in place of the key over 'parent'",
        "parent_tenant_id: Uuid; parent_id: Uuid; "
            + "parent: Parent by (tenant_id shared with parent_tenant_id, id shared with parent_id); "
            + "rules { primary(parent_tenant_id, parent_id) }"
    )]
    [Arguments(
        Coded,
        "parent: Parent; rules { primary(parent) }",
        Head
            + "declare 'parent_code: Int @primary' and write "
            + "'parent: Parent by (code shared with parent_code)', in place of the key over 'parent'",
        "parent_code: Int @primary; parent: Parent by (code shared with parent_code)"
    )]
    [Arguments(
        Enrolled,
        "parent: Parent; rules { primary(parent) }",
        Head
            + "declare 'parent_school_id: Uuid', 'parent_number: Int' and "
            + "'rules { primary(parent_school_id, parent_number) }' and write "
            + "'parent: Parent by (school.id shared with parent_school_id, number shared with parent_number)', "
            + "in place of the key over 'parent'",
        "parent_school_id: Uuid; parent_number: Int; "
            + "parent: Parent by (school.id shared with parent_school_id, number shared with parent_number); "
            + "rules { primary(parent_school_id, parent_number) }"
    )]
    [Arguments(
        Tenant,
        "tenant_id: Uuid; id: Uuid; parent: Parent by (tenant_id shared, id shared); rules { primary(parent) }",
        Head
            + "it owns no column, so write 'rules { primary(tenant_id, id) }', in place of the key over 'parent'",
        "tenant_id: Uuid; id: Uuid; parent: Parent by (tenant_id shared, id shared); rules { primary(tenant_id, id) }"
    )]
    [Arguments(
        "entity Parent { code: String(10) @primary }",
        "parent: Parent; rules { primary(parent) }",
        Head
            + "declare 'parent_code: String(10) @primary' and write "
            + "'parent: Parent by (code shared with parent_code)', in place of the key over 'parent'",
        "parent_code: String(10) @primary; parent: Parent by (code shared with parent_code)"
    )]
    [Arguments(
        "entity Parent { code: String @primary @postgres::column_type(\"citext\") }",
        "parent: Parent; rules { primary(parent) }",
        Head
            + "declare 'parent_code: String @postgres::column_type(\"citext\") @primary' and write "
            + "'parent: Parent by (code shared with parent_code)', in place of the key over 'parent'",
        "parent_code: String @postgres::column_type(\"citext\") @primary; parent: Parent by (code shared with parent_code)"
    )]
    [Arguments(
        "alias Label = String(10)\nentity Parent { code: Label @primary }",
        "parent: Parent; rules { primary(parent) }",
        Head
            + "declare 'parent_code: Label @primary' and write "
            + "'parent: Parent by (code shared with parent_code)', in place of the key over 'parent'",
        "parent_code: Label @primary; parent: Parent by (code shared with parent_code)"
    )]
    public async Task A_reference_alone_in_a_key_is_told_the_form_that_builds(
        string parents,
        string refused,
        string message,
        string told
    )
    {
        var result = GeneratedOutput.Run(Schema(parents, refused));

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM036"]);
        await Assert.That(GeneratedOutput.Messages(result)[0]).IsEqualTo(message);
        await Assert.That(GeneratedCodeCompilation.Errors(Schema(parents, told), "")).IsEmpty();
        await Assert
            .That(GeneratedOutput.Ids(GeneratedOutput.Run(Schema(parents, told))))
            .IsEmpty();
    }

    [Test]
    [Arguments(
        "parent: Parent?; rules { primary(parent) }",
        "reference 'parent' is optional, and a key takes only required references: take it out of the key, "
            + "declare 'parent_id: Uuid @primary' and write 'parent: Parent by (id shared with parent_id)', "
            + "without '?'"
    )]
    [Arguments(
        "n: Int; parent: Parent?; rules { primary(n, parent) }",
        "reference 'parent' is optional, and a key takes only required references: write it without '?'"
    )]
    public async Task An_optional_reference_in_a_key_has_a_message_of_its_own(
        string refused,
        string message
    )
    {
        var result = GeneratedOutput.Run(Schema(Single, refused));

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM036"]);
        await Assert.That(GeneratedOutput.Messages(result)[0]).IsEqualTo(message);
    }

    // A key over what leads back to the entity has no form to write.
    [Test]
    public async Task A_reference_to_the_entity_itself_alone_in_its_key_is_refused_without_a_form()
    {
        var result = GeneratedOutput.Run(
            "module app\nentity Child { parent: Child; rules { primary(parent) } }"
        );

        await Assert
            .That(GeneratedOutput.Messages(result))
            .Contains(Head + "a key takes a reference along with another member");
    }

    private static string Schema(string parents, string child) =>
        $"module app\n{parents}\nentity Child {{ {child} }}";
}
