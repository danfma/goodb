using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A text is a value of a Json or a JsonText where it is a JSON document (033).</summary>
public sealed class JsonLiteralTests
{
    private const string Schema = """
        module app;

        scalar Payload extending Json;

        entity Doc {
          @primary id: Int;
          body: Json;
          spare: Json?;
          wrapped: Payload;
          raw: JsonText;
          title: String;
        }
        """;

    [Test]
    [Arguments("""d.body == "{\"a\": 1}" """)]
    [Arguments("""d.wrapped != "{ \"b\" : [1, {\"c\": null}], \"a\": \"x\" }" """)]
    [Arguments("""d.body == "\"text\"" """)]
    [Arguments("""d.body == "\"a \\\" \\\\ \\/ \\b \\f \\n \\r \\t \\u00e9\"" """)]
    [Arguments("""d.body == "\"\\ud83d\\ude00\"" """)]
    [Arguments("""d.body == "\r\n\t {\"\": -1.5e+3, \"\": []} " """)]
    [Arguments(""" "[true,false]" == d.body""")]
    [Arguments("""d.body in ["{}", "[{}, []]"]""")]
    [Arguments("""d.body == (d.id == 1 ? "1" : "{\"a\": 2}")""")]
    [Arguments("""(d.spare ?? "{\"a\": 1}") == d.body""")]
    [Arguments("""d.body == "1e131071" """)]
    [Arguments("""d.body == "[0e1000000, 1e-16383]" """)]
    public async Task A_JSON_document_compiles(string predicate)
    {
        var run = RunOf(Query(predicate));

        await Assert.That(run.Diagnostics).IsEmpty();
        await Assert.That(run.CompilationErrors).IsEmpty();
    }

    [Test]
    [Arguments("""d.body == "not json" """, "\"not json\"")]
    [Arguments("""d.wrapped != "nope" """, "\"nope\"")]
    [Arguments("""("nope") == d.body""", "\"nope\"")]
    [Arguments("""d.spare in ["{}", "nope"]""", "\"nope\"")]
    [Arguments("""d.body not in ["nope"]""", "\"nope\"")]
    [Arguments("""d.body == (d.id == 1 ? "nope" : d.body)""", "\"nope\"")]
    [Arguments("""d.body == (d.id == 1 ? "1" : "nope")""", "\"nope\"")]
    [Arguments("""(d.spare ?? "nope") == d.body""", "\"nope\"")]
    [Arguments("""("nope" ?? d.spare) == d.body""", "\"nope\"")]
    [Arguments("""d.body == "" """, "\"\"")]
    [Arguments("""d.body == "{a: 1}" """, "\"{a: 1}\"")]
    [Arguments("""d.body == "{'a': 1}" """, "\"{'a': 1}\"")]
    [Arguments(
        """d.body == "{\"a\": 1,}" """,
        """
            "{\"a\": 1,}"
            """
    )]
    [Arguments(
        """d.body == "{\"a\" 1}" """,
        """
            "{\"a\" 1}"
            """
    )]
    [Arguments(
        """d.body == "{\"a\": }" """,
        """
            "{\"a\": }"
            """
    )]
    [Arguments(
        """d.body == "{\"a\": 1]" """,
        """
            "{\"a\": 1]"
            """
    )]
    [Arguments("""d.body == "[1}" """, "\"[1}\"")]
    [Arguments("""d.body == "{1: 1}" """, "\"{1: 1}\"")]
    [Arguments(
        """d.body == "\"open" """,
        """
            "\"open"
            """
    )]
    [Arguments(
        """d.body == "\"\\x\"" """,
        """
            "\"\\x\""
            """
    )]
    [Arguments(
        """d.body == "\"\\u12g4\"" """,
        """
            "\"\\u12g4\""
            """
    )]
    [Arguments(
        """d.body == "\"a\nb\"" """,
        """
            "\"a\nb\""
            """
    )]
    [Arguments("""d.body == "{} {}" """, "\"{} {}\"")]
    // Documents that jsonb refuses.
    [Arguments(
        """d.body == "\"\\u0000\"" """,
        """
            "\"\\u0000\""
            """
    )]
    [Arguments(
        """d.body == "{\"\\ud800\": 1}" """,
        """
            "{\"\\ud800\": 1}"
            """
    )]
    [Arguments(
        """d.body == "\"\\udc00\"" """,
        """
            "\"\\udc00\""
            """
    )]
    [Arguments(
        """d.body == "\"\\ud800\\u0041\"" """,
        """
            "\"\\ud800\\u0041\""
            """
    )]
    // Numbers that jsonb does not hold.
    [Arguments("""d.body == "1e1000000" """, "\"1e1000000\"")]
    [Arguments("""d.wrapped != "[1e-16384]" """, "\"[1e-16384]\"")]
    public async Task Another_text_is_refused_where_it_is_written(string predicate, string at)
    {
        var source = Schema + "\n\n" + Query(predicate);
        var run = RunOf(Query(predicate));

        var diagnostic = await Assert.That(run.Diagnostics).HasSingleItem();
        var span = diagnostic!.Location.SourceSpan;

        await Assert.That(diagnostic.Id).IsEqualTo("ORM290");
        await Assert.That(source.Substring(span.Start, span.Length)).IsEqualTo(at);

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains("""is not a JSON document""")
            .And.Contains(
                """
                such as "{\"name\": \"Ada\"}"
                """
            );
    }

    [Test]
    [Arguments("""update Doc d where d.id == 1 set { d.body = d.id == 1 ? "nope" : d.body }""")]
    [Arguments("""update Doc d where d.id == 1 set { d.spare = d.spare ?? "nope" }""")]
    [Arguments("""update Doc d where d.id == 1 set { d.body = ("nope") }""")]
    [Arguments("""update Doc d where d.id == 1 set { d.raw = ("nope") }""")]
    [Arguments("""delete Doc d where d.body == "nope" """)]
    [Arguments(
        """
            insert Doc d { d.id = 1 d.body = ("nope") d.wrapped = "1" d.raw = "1" d.title = "t" }
            """
    )]
    public async Task A_mutation_refuses_it_in_its_values_and_its_filter(string statement)
    {
        var run = RunOf($"mutation m() {{ {statement} }}");

        await Assert.That(run.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM290"]);
    }

    // No text would make it a comparison that the type has.
    [Test]
    [Arguments("""d.raw == "nope" """)]
    [Arguments("""("{}") != d.raw""")]
    [Arguments("""d.raw == (d.id == 1 ? "nope" : "x")""")]
    [Arguments("""d.body < "nope" """)]
    [Arguments(""" "nope" >= d.body""")]
    public async Task A_comparison_the_type_lacks_is_refused_as_such(string predicate)
    {
        var run = RunOf(Query(predicate));

        await Assert.That(run.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM041"]);
    }

    [Test]
    public async Task A_mutation_takes_documents_in_its_values()
    {
        var run = RunOf(
            """
            mutation m() {
              insert Doc d { d.id = 1 d.body = ("{\"a\": 1}") d.wrapped = "{\"a\": 1}" d.raw = 1 < 2 ? "\"\\u0000\"" : "[\"x\"]" d.title = "t" }
            }
            """
        );

        await Assert.That(run.Diagnostics).IsEmpty();
        await Assert.That(run.CompilationErrors).IsEmpty();
    }

    [Test]
    [Arguments("""@check(body != "nope")""", "ORM058")]
    [Arguments("""@check(body in ["{}", "nope"])""", "ORM058")]
    [Arguments("""@check("nope" == body)""", "ORM058")]
    public async Task A_check_refuses_another_text(string check, string id)
    {
        var run = RunOf($"{check} entity Bad {{ @primary id: Int; body: Json; spare: Json?; }}");

        var diagnostic = await Assert.That(run.Diagnostics).HasSingleItem();

        await Assert.That(diagnostic!.Id).IsEqualTo(id);

        await Assert
            .That(diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .Contains(
                """
                such as "{\"name\": \"Ada\"}"
                """
            );
    }

    // What a jsonb does not hold is a document all the same, so the author is told of the limit.
    [Test]
    [Arguments("""@default("nope") body: Json;""", false)]
    [Arguments("""@default("\"\u0000\"") body: Json;""", true)]
    [Arguments("""@default("nope") body: JsonText;""", false)]
    [Arguments("""@default("1e131072") body: Json;""", true)]
    public async Task A_default_refuses_another_text(string member, bool isOfABinaryDocument)
    {
        var run = RunOf($"entity Bad {{ @primary id: Int; {member} }}");

        var diagnostic = await Assert.That(run.Diagnostics).HasSingleItem();
        var message = diagnostic!.GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(diagnostic.Id).IsEqualTo("ORM058");
        await Assert.That(message).Contains("write a JSON document in quotes");

        if (isOfABinaryDocument)
        {
            await Assert.That(message).Contains("no half of a surrogate pair");

            await Assert
                .That(message)
                .Contains("131072 digits before the point and 16383 after it");
        }
    }

    [Test]
    public async Task A_schema_takes_documents_with_members()
    {
        var run = RunOf(
            """
            @check(body != "{\"banned\": true}")
            entity Good {
              @primary id: Int;
              @default("{\"kind\": \"new\"}") body: Json;
              @default("\"\\u0000\"") raw: JsonText;
              @default("1e1000000") big: JsonText;
              @one_of("{\"a\": 1}", "[\"x\"]") picked: Json;
              @default("\"say \u0022hi\u0022,\n\"") quoted: Json;
            }
            """
        );

        await Assert.That(run.Diagnostics).IsEmpty();
        await Assert.That(run.CompilationErrors).IsEmpty();
    }

    private static string Query(string predicate) =>
        $"query q() {{ from d in Doc where {predicate} select d }}";

    private static Run RunOf(string units)
    {
        var source = Schema + "\n\n" + units;

        var generation = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        return new Run(
            [.. generation.Diagnostics],
            [.. GeneratedCodeCompilation.Errors(source, string.Empty)]
        );
    }

    private sealed record Run(Diagnostic[] Diagnostics, Diagnostic[] CompilationErrors);
}
