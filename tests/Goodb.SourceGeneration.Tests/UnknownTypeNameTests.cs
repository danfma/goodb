using System.Globalization;
using Goodb.SourceGeneration.Emit;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A name that is no type is told which value types there are, wherever a type is written.</summary>
public sealed class UnknownTypeNameTests
{
    private const string Schema = """
        module app;

        entity T { id: Int @primary; tags: Set<String>; prices: Map<String, Int>; }
        """;

    private const string ValueTypes =
        "String, Char, Byte, Short, Int, Long, Float, Double, Decimal, Bool, Uuid, DateTime, LocalDateTime, Date, Time, Bytes, Json, JsonText";

    [Test]
    [Arguments("entity A { id: Int @primary; x: string; }", "ORM003")]
    [Arguments("entity A { id: Int @primary; x: Set<text>; }", "ORM003")]
    [Arguments("entity A { id: Int @primary; x: Integer; }", "ORM002")]
    [Arguments("entity A { id: Int @primary; x: Set<Text>; }", "ORM002")]
    [Arguments("scalar S extending Integer;", "ORM033")]
    [Arguments("function f(x: Integer): String = \"f\";", "ORM370")]
    [Arguments("function f(): Integer = \"f\";", "ORM370")]
    [Arguments("query q(a: Integer) { from t in T where t.id == a select t }", "ORM001")]
    [Arguments("query q(a: string) { from t in T select t }", "ORM001")]
    [Arguments("query q(a: List<Nope>) { from t in T where t.id in a select t }", "ORM001")]
    public async Task The_message_lists_the_value_types(string declaration, string id)
    {
        var messages = Messages(declaration);

        await Assert.That(messages).Count().IsEqualTo(1);
        await Assert.That(messages[0]).StartsWith(id + " ");
        await Assert.That(messages[0]).EndsWith($"; the value types are {ValueTypes}");
    }

    [Test]
    public async Task The_list_is_of_every_value_type_there_is()
    {
        await Assert.That(TypeMap.ValueTypes).IsEqualTo(ValueTypes);

        await Assert.That(TypeMap.Names).IsEquivalentTo(ValueTypes.Split(", "));
    }

    [Test]
    [Arguments("t.tags.Contains(x => x == \"a\")", "Contains")]
    [Arguments("t.prices.ContainsKey(x => x == \"a\")", "ContainsKey")]
    public async Task A_lambda_where_a_method_of_a_collection_takes_a_value_is_said_so(
        string condition,
        string method
    )
    {
        var messages = Messages($"query q() {{ from t in T where {condition} select t }}");

        await Assert
            .That(messages)
            .IsEquivalentTo([
                $"ORM065 '{method}' of a collection of values takes the value that is sought, and no lambda",
            ]);
    }

    private static string[] Messages(string declaration) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(
                    new TestAdditionalText("schema/app.goql", Schema + "\n" + declaration)
                )
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics.Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}"),
        ];
}
