using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Requests;

// Feature 039, third slice: where what is named is declared.
public sealed class DefinitionTests
{
    private const string Definition = "textDocument/definition";

    [Test]
    public async Task The_capability_is_announced()
    {
        await using var session = await Open();

        await Assert.That(session.Capabilities["definitionProvider"]!.GetValue<bool>()).IsTrue();
    }

    [Test]
    public async Task A_member_is_found_in_another_file_that_is_not_open()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", AskedDocuments.Schema);
        session.Send("units.goql", AskedDocuments.Units);

        var answer = await session.At(Definition, "units.goql", "name\n");

        var found = answer["result"]!;

        await Assert
            .That(found["uri"]!.GetValue<string>())
            .IsEqualTo(session.Project.UriOf("schema.goql"));

        await Assert.That(EditorSession.RangeOf(found)).IsEqualTo("5:2-5:6");
    }

    [Test]
    public async Task The_end_of_a_name_is_of_the_name()
    {
        await using var session = await Open();
        session.Send("units.goql", AskedDocuments.Units);
        session.Send("schema.goql", AskedDocuments.Schema);

        var answer = await session.At(Definition, "units.goql", "next, ", skip: 4);

        await Assert.That(EditorSession.RangeOf(answer["result"]!)).IsEqualTo("4:6-4:10");
    }

    [Test]
    [Arguments("select")]
    [Arguments("String")]
    [Arguments("\n\nquery")]
    public async Task Where_nothing_is_declared_the_answer_is_null(string marker)
    {
        await using var session = await Open();
        session.Send("units.goql", AskedDocuments.Units);

        var answer = await session.At(Definition, "units.goql", marker);

        await Assert.That(answer.ContainsKey("result")).IsTrue();
        await Assert.That(answer["result"]).IsNull();
    }

    [Test]
    public async Task A_file_with_a_syntax_error_answers_for_what_was_read()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", AskedDocuments.Schema);
        session.Send("units.goql", AskedDocuments.Units + "query broken( {\n");

        var answer = await session.At(Definition, "units.goql", "Book");

        await Assert.That(EditorSession.RangeOf(answer["result"]!)).IsEqualTo("8:7-8:11");
    }

    private static Task<EditorSession> Open() => EditorSession.Open(new SampleProject());
}
