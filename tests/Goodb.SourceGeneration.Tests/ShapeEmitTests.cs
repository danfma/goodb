using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 009 US1: a root-object shape `select a { title, writer: { name } }` emits a JOIN-flattened SELECT,
// nested immutable records (shape = type), and a positional recursive materializer.
public sealed class ShapeEmitTests
{
    private const string Schema = """
        module app;

        entity Author {
          id: Uuid { constraint primary; }
          name: String;
        }

        entity Article {
          id: Uuid { constraint primary; }
          title: String;
          writer: Author;
        }
        """;

    private const string Queries = """
        module app;

        query article_card(@id: Uuid) {
          from a in Article
          where a.id == @id
          select a {
            title,
            writer: { name }
          }
        }
        """;

    private const string ToManySchema = """
        module app;

        entity Article {
          id: Uuid { constraint primary; }
          title: String;
          tags: Set<Tag>;
        }

        entity Tag {
          id: Uuid { constraint primary; }
          label: String;
          votes: Int;
          article: Article;
        }
        """;

    private const string ToManyQueries = """
        module app;

        query article_tags(@id: Uuid) {
          from a in Article
          where a.id == @id
          select a {
            title,
            tags: { label, votes }
          }
        }
        """;

    private static string Run() => Run(Schema, Queries);

    private static string Run(string schema, string queries)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/app.goql", schema),
            new TestAdditionalText("schema/app.goql", queries)
        );
        driver = driver.RunGenerators(CSharpCompilation.Create("Tests"));
        var sources = driver.GetRunResult().Results.SelectMany(r => r.GeneratedSources);
        return string.Join("\n", sources.Select(s => s.SourceText.ToString()));
    }

    [Test]
    public async Task Shape_emits_nested_records_join_sql_and_materializer()
    {
        var generated = Run();

        // Nested immutable records: shape = type (to-one required ref ⇒ non-null nested member).
        await Assert
            .That(generated)
            .Contains(
                "public sealed record ArticleCardResult(string Title, ArticleCardResultWriter Writer);"
            );
        await Assert
            .That(generated)
            .Contains("public sealed record ArticleCardResultWriter(string Name);");

        // JOIN-flattened SELECT (PostgreSQL): root scalar, nested scalar; INNER JOIN.
        await Assert
            .That(generated)
            .Contains(
                "SELECT \"a\".\"title\", \"writer\".\"name\" "
                    + "FROM \"app\".\"article\" \"a\" "
                    + "INNER JOIN \"app\".\"author\" \"writer\" ON \"a\".\"writer_id\" = \"writer\".\"id\" "
                    + "WHERE \"a\".\"id\" = $1"
            );

        // SQLite variant: folded table names, @pN placeholder.
        await Assert
            .That(generated)
            .Contains(
                "SELECT \"a\".\"title\", \"writer\".\"name\" "
                    + "FROM \"app.article\" \"a\" "
                    + "INNER JOIN \"app.author\" \"writer\" ON \"a\".\"writer_id\" = \"writer\".\"id\" "
                    + "WHERE \"a\".\"id\" = @p1"
            );

        // Recursive positional materializer; a required reference needs no key to tell whether it is absent.
        await Assert
            .That(generated)
            .Contains(
                "static reader => new ArticleCardResult(reader.GetValue<string>(0), "
                    + "new ArticleCardResultWriter(reader.GetValue<string>(1)))"
            );
    }

    [Test]
    public async Task Collection_emits_one_column_per_member_and_one_reader_for_every_dialect()
    {
        var generated = Run(ToManySchema, ToManyQueries);

        await Assert
            .That(generated)
            .Contains(
                "public sealed record ArticleTagsResult(string Title, global::System.Collections.Generic.IReadOnlyList<ArticleTagsResultTags> Tags);"
            );
        await Assert
            .That(generated)
            .Contains("public sealed record ArticleTagsResultTags(string Label, int Votes);");

        // PostgreSQL: one typed array per column.
        await Assert
            .That(generated)
            .Contains(
                "SELECT \"a\".\"title\", \"tags\".c0, \"tags\".c1 FROM \"app\".\"article\" \"a\" "
                    + "CROSS JOIN LATERAL (SELECT array_agg(\"tags\".\"label\") AS c0, array_agg(\"tags\".\"votes\") AS c1 "
                    + "FROM \"app\".\"tag\" \"tags\" WHERE \"tags\".\"article_id\" = \"a\".\"id\") \"tags\" "
                    + "WHERE \"a\".\"id\" = $1"
            );

        // SQLite: every column in one JSON value; the second ordinal is only reserved.
        await Assert
            .That(generated)
            .Contains(
                "SELECT \"a\".\"title\", (SELECT json_array(json_group_array(\"tags\".\"label\"), json_group_array(\"tags\".\"votes\")) "
                    + "FROM \"app.tag\" \"tags\" WHERE \"tags\".\"article_id\" = \"a\".\"id\"), NULL "
                    + "FROM \"app.article\" \"a\" WHERE \"a\".\"id\" = @p1"
            );

        await Assert
            .That(generated)
            .Contains(
                "static reader => new ArticleTagsResult(reader.GetValue<string>(0), __ReadArticleTagsResultTags(reader.GetCollection(1)))"
            );
        await Assert.That(generated).Contains("var column1 = rows.ReadColumn<int>();");
        await Assert
            .That(generated)
            .Contains("elements[i] = new ArticleTagsResultTags(column0[i], column1[i]);");
    }

    [Test]
    public async Task Members_after_a_collection_skip_the_ordinals_it_takes()
    {
        var generated = Run(
            ToManySchema,
            """
            module app;

            query article_tags(@id: Uuid) {
              from a in Article
              where a.id == @id
              select a { tags: { label, votes }, title }
            }
            """
        );

        await Assert
            .That(generated)
            .Contains(
                "new ArticleTagsResult(__ReadArticleTagsResultTags(reader.GetCollection(0)), reader.GetValue<string>(2))"
            );
    }

    [Test]
    public async Task Collection_inside_a_collection_reports_ORM037()
    {
        var ids = DiagnosticIds(
            """
            module app;

            entity Blog { id: Uuid { constraint primary; } articles: Set<Article>; }
            entity Article { id: Uuid { constraint primary; } blog: Blog; tags: Set<Tag>; }
            entity Tag { id: Uuid { constraint primary; } label: String; article: Article; }

            query blogs() { from b in Blog select b { articles: { tags: { label } } } }
            """
        );

        await Assert.That(ids).IsEquivalentTo(["ORM037"]);
    }

    [Test]
    public async Task Collection_without_a_reference_back_reports_ORM038()
    {
        var ids = DiagnosticIds(
            """
            module app;

            entity Article { id: Uuid { constraint primary; } tags: Set<Tag>; }
            entity Tag { id: Uuid { constraint primary; } label: String; }

            query articles() { from a in Article select a { tags: { label } } }
            """
        );

        await Assert.That(ids).IsEquivalentTo(["ORM038"]);
    }

    [Test]
    public async Task Collection_with_two_references_back_reports_ORM039()
    {
        var ids = DiagnosticIds(
            """
            module app;

            entity User { id: Uuid { constraint primary; } messages: Set<Message>; }
            entity Message { id: Uuid { constraint primary; } text: String; sender: User; recipient: User; }

            query users() { from u in User select u { messages: { text } } }
            """
        );

        await Assert.That(ids).IsEquivalentTo(["ORM039"]);
    }

    [Test]
    [Arguments("select a { title, writer: { name } }", "a.title")]
    [Arguments("select { headline = a.title, author = a.writer.name }", "a.title")]
    [Arguments("select a", "a.writer.name")]
    public async Task An_optional_filter_without_when_is_reported_in_a_relational_query(
        string select,
        string member
    )
    {
        var ids = DiagnosticIds(
            $$"""
            module app;

            entity Author { id: Uuid { constraint primary; } name: String; }
            entity Article { id: Uuid { constraint primary; } title: String; writer: Author; }

            query articles(@value: optional String) { from a in Article where {{member}} == @value {{select}} }
            """
        );

        await Assert.That(ids).IsEquivalentTo(["ORM061"]);
    }

    [Test]
    [Arguments("select a { }")]
    [Arguments("select a { writer: { } }")]
    [Arguments("select a { tags: { } }")]
    public async Task Empty_shape_reports_a_syntax_error(string select)
    {
        var ids = DiagnosticIds(
            $$"""
            module app;

            entity Author { id: Uuid { constraint primary; } name: String; }
            entity Article { id: Uuid { constraint primary; } writer: Author; tags: Set<Tag>; }
            entity Tag { id: Uuid { constraint primary; } label: String; article: Article; }

            query articles() { from a in Article {{select}} }
            """
        );

        await Assert.That(ids).Contains("ORM001");
    }

    [Test]
    public async Task References_with_the_same_name_on_different_paths_are_joined_apart()
    {
        var generated = Run(
            """
            module app;

            entity Company { id: Uuid { constraint primary; } name: String; }
            entity Person { id: Uuid { constraint primary; } company: Company; }
            entity Article { id: Uuid { constraint primary; } writer: Person; editor: Person?; }
            """,
            """
            module app;

            query companies() {
              from a in Article
              select { writer = a.writer.company.name, editor = a.editor.company.name }
            }
            """
        );

        await Assert
            .That(generated)
            .Contains("SELECT \"writer.company\".\"name\", \"editor.company\".\"name\" FROM");
        await Assert
            .That(generated)
            .Contains(
                "LEFT JOIN \"app\".\"company\" \"editor.company\" ON \"editor\".\"company_id\""
            );
        await Assert
            .That(generated)
            .Contains("public sealed record CompaniesResult(string Writer, string? Editor);");
    }

    [Test]
    [Arguments("select a { title, title }")]
    [Arguments("select a { writer: { name, name } }")]
    public async Task Repeated_member_reports_ORM028(string select)
    {
        var ids = DiagnosticIds(
            $$"""
            module app;

            entity Author { id: Uuid { constraint primary; } name: String; }
            entity Article { id: Uuid { constraint primary; } title: String; writer: Author; }

            query articles() { from a in Article {{select}} }
            """
        );

        await Assert.That(ids).IsEquivalentTo(["ORM028"]);
    }

    private static string[] DiagnosticIds(string source)
    {
        var driver = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"));

        return [.. driver.GetRunResult().Results.SelectMany(x => x.Diagnostics).Select(x => x.Id)];
    }
}
