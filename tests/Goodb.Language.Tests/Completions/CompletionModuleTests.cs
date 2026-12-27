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
    [Arguments("|", "Coded, Mine")]
    [Arguments("platform.|", "Based, Coded")]
    [Arguments("platform.Co|", "Based, Coded")]
    [Arguments("platform.Coded, platform.|", "Based")]
    [Arguments("other.|", "Based")]
    public async Task A_base_of_another_module_is_offered(string written, string offered)
    {
        var labels = Asked.Labels(
            $"module shop;\ntrait Mine {{ m: Int; }}\nentity Line extending {written} {{ id: Int @primary; }}",
            Platform + "\ntrait Coded { code: String; }\nabstract entity Based { level: Int; }",
            "module other;\ntrait Based { rank: Int; }"
        );

        await Assert.That(string.Join(", ", labels)).IsEqualTo(offered);
    }

    // The file that is asked about has no alias, so nothing of it says that one may stand there.
    [Test]
    [Arguments("entity Line { id: Int @primary; at: platform.| }", "Day, Days, Mark, Boss", "")]
    [Arguments("query q(at: platform.|) { from l in Line select l }", "Day, Days", "Boss")]
    [Arguments("query q() { from o in platform.| }", "Boss", "Day, Days, Mark")]
    public async Task After_a_module_an_alias_is_offered_where_what_it_names_may_stand(
        string declaration,
        string offered,
        string refused
    )
    {
        var labels = Asked.Labels(
            "module shop;\n" + declaration,
            Platform
                + "\nalias Day = Date;\nalias Days = Set<Date>;\nalias Mark = Code;\nalias Boss = Operator;"
        );

        foreach (var name in Listed(offered))
        {
            await Assert.That(labels).Contains(name);
        }

        foreach (var name in Listed(refused))
        {
            await Assert.That(labels).DoesNotContain(name);
        }

        static string[] Listed(string names) =>
            names.Split(", ", StringSplitOptions.RemoveEmptyEntries);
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
