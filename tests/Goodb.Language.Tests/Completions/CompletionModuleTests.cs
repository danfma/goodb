using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 049: what may be written after 'module.', and what another file declares.
public sealed class CompletionModuleTests
{
    private const string Platform = """
        module platform;

        scalar Code extending String;

        entity Operator {
            id: Uuid @primary;
            name: String;
        }

        function slug(value: String): String = "lower";
        """;

    [Test]
    public async Task A_member_may_be_typed_by_an_entity_of_another_file()
    {
        var labels = Asked.Labels(
            "module shop;\nentity Line { id: Int @primary; who: | }",
            Asked.Shop
        );

        await Assert.That(labels).Contains("Customer");
    }

    [Test]
    public async Task After_a_module_a_member_is_offered_what_that_module_declares()
    {
        var labels = Asked.Labels(
            "module shop;\nentity Line { id: Int @primary; who: platform.| }",
            Platform
        );

        await Assert.That(labels).IsEquivalentTo(["Code", "Operator"]);
    }

    [Test]
    public async Task After_a_module_a_source_is_offered_its_entities()
    {
        var labels = Asked.Labels("module shop;\nquery q() { from o in platform.| }", Platform);

        await Assert.That(labels).IsEquivalentTo(["Operator"]);
    }

    [Test]
    public async Task After_a_module_a_value_is_offered_its_functions()
    {
        var labels = Asked.Labels(
            "module shop;\nentity Line { id: Int @primary; name: String; }\n"
                + "query q() { from l in Line select { slug = platform.| } }",
            Platform
        );

        await Assert.That(labels).IsEquivalentTo(["slug"]);
    }

    [Test]
    public async Task A_page_bound_is_offered_no_function_of_another_module()
    {
        var labels = Asked.Labels(
            "module shop;\nentity Line { id: Int @primary; }\n"
                + "query q(size: Int) { from l in Line take | select l }",
            Platform
        );

        await Assert.That(labels).IsEquivalentTo(["size"]);
    }
}
