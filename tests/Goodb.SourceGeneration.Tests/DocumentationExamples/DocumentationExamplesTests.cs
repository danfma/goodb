using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests.DocumentationExamples;

/// <summary>
/// Compiles every GoodbQL and GOML code block under <c>docs/</c> so that documentation examples cannot
/// drift from the compiler or generated C#.
/// </summary>
public sealed class DocumentationExamplesTests
{
    private static readonly string DocsFolder = Path.Combine(RepositoryRoot.Folder, "docs");

    [Test]
    public async Task Every_documentation_example_compiles()
    {
        var pages = DiscoverMarkdownPages();
        var totalExamples = 0;
        var failures = new List<string>();

        foreach (var page in pages)
        {
            var fullPath = Path.Combine(DocsFolder, page);

            var parsed = DocumentationExampleParser.Parse(
                $"docs/{page}",
                File.ReadAllText(fullPath)
            );

            failures.AddRange(parsed.Errors);

            foreach (var example in parsed.Examples)
            {
                totalExamples += 1;
                failures.AddRange(DocumentationExampleCompiler.Compile(example));
            }
        }

        await Assert.That(totalExamples).IsGreaterThanOrEqualTo(120);

        if (failures.Count > 0)
        {
            Assert.Fail(
                $"{failures.Count} documentation example failure(s):\n{string.Join("\n", failures)}"
            );
        }
    }

    [Test]
    public async Task Parser_resolves_named_and_defined_declarations_and_inline_context()
    {
        const string markdown = """
            <!-- example:define extra goql
            entity Tag { id: Uuid @primary; label: String; }
            -->

            <!-- example:name base -->
            ```goql
            module app;

            entity User { id: Uuid @primary; email: String; }
            ```

            <!-- example:uses base, extra -->
            <!-- example:csharp
            namespace App;
            public sealed record UserView(string Email);
            -->
            ```goql
            query users() {
              from u in User
              select { Email = u.email } into App.UserView
            }
            ```
            """;

        var parsed = DocumentationExampleParser.Parse("docs/sample.md", markdown);

        await Assert.That(parsed.Errors).IsEmpty();
        await Assert.That(parsed.Examples).Count().IsEqualTo(2);
        await Assert.That(parsed.Examples[1].Snippets).Count().IsEqualTo(3);

        var problems = parsed.Examples.SelectMany(DocumentationExampleCompiler.Compile).ToList();
        await Assert.That(problems).IsEmpty();
    }

    [Test]
    public async Task Parser_wraps_partial_fragments_and_handles_indented_and_tilde_fences()
    {
        const string markdown = """
            - Indented block:

              <!-- example:goql
              entity Writer { id: Int @primary; }
              -->
              <!-- example:wrap
              entity Work {
                id: Int @primary;
                /* block */
              }
              -->
              ~~~goql
              writer: Writer @column("author_ref");
              ~~~
            """;

        var parsed = DocumentationExampleParser.Parse("docs/fragment.md", markdown);

        await Assert.That(parsed.Errors).IsEmpty();
        await Assert.That(parsed.Examples).Count().IsEqualTo(1);

        var problems = DocumentationExampleCompiler.Compile(parsed.Examples[0]);
        await Assert.That(problems).IsEmpty();
    }

    [Test]
    public async Task Parser_reports_dangling_unknown_and_unused_directives_and_retired_dql()
    {
        const string markdown = """
            <!-- example:define unused goql
            entity Unused { id: Int @primary; }
            -->

            <!-- example:unknown -->
            <!-- example:uses missing -->
            <!-- example:goql
            entity Orphan { id: Int @primary; }
            -->

            Plain prose interrupts the directive.

            ```dql
            module app;
            entity User { id: Int @primary; }
            ```
            """;

        var parsed = DocumentationExampleParser.Parse("docs/bad.md", markdown);
        var joined = string.Join("\n", parsed.Errors);

        await Assert.That(joined).Contains("unknown example directive 'example:unknown'");
        await Assert.That(joined).Contains("unknown example declaration 'missing'");
        await Assert.That(joined).Contains("not followed by a goql or goml code block");
        await Assert.That(joined).Contains("retired language 'dql'");
        await Assert.That(joined).Contains("unused example definition 'unused'");
    }

    [Test]
    public async Task Compiler_fails_for_broken_goql_broken_goml_and_missing_csharp_type()
    {
        const string brokenGoql = """
            ```goql
            module app;

            query bad() {
              from u in MissingEntity
              select u
            }
            ```
            """;

        const string brokenGoml = """
            ```goml
            module app;

            alter entity MissingEntity {
              add name: String;
            }
            ```
            """;

        const string missingCSharp = """
            ```goql
            module app;

            entity User { id: Uuid @primary; email: String; }

            query emails() {
              from u in User
              select { Email = u.email } into Missing.UserDto
            }
            ```
            """;

        var goqlProblems = DocumentationExampleCompiler.Compile(
            DocumentationExampleParser.Parse("docs/a.md", brokenGoql).Examples[0]
        );

        var gomlProblems = DocumentationExampleCompiler.Compile(
            DocumentationExampleParser.Parse("docs/b.md", brokenGoml).Examples[0]
        );

        var csharpProblems = DocumentationExampleCompiler.Compile(
            DocumentationExampleParser.Parse("docs/c.md", missingCSharp).Examples[0]
        );

        await Assert.That(goqlProblems).IsNotEmpty();
        await Assert.That(gomlProblems).IsNotEmpty();
        await Assert.That(string.Join("\n", csharpProblems)).Contains("C# ");
    }

    [Test]
    public async Task Allow_warning_permits_only_named_warnings_and_never_errors()
    {
        const string warned = """
            <!-- example:allow-warning ORM585 -->
            ```goql
            module app;

            entity Audit { id: Long @primary @generated; note: String; }
            entity Order { id: Uuid @primary; }

            mutation log_and_create(id: Uuid, note: String) {
              insert Audit a { a.note = note }
              atomic {
                insert Order o { o.id = id }
              }
            }
            ```
            """;

        const string errored = """
            <!-- example:allow-warning ORM010 -->
            ```goql
            module app;

            query bad() {
              from u in MissingEntity
              select u
            }
            ```
            """;

        var warnedProblems = DocumentationExampleCompiler.Compile(
            DocumentationExampleParser.Parse("docs/warned.md", warned).Examples[0]
        );

        var erroredProblems = DocumentationExampleCompiler.Compile(
            DocumentationExampleParser.Parse("docs/errored.md", errored).Examples[0]
        );

        await Assert.That(warnedProblems).IsEmpty();
        await Assert.That(string.Join("\n", erroredProblems)).Contains("ORM010");
    }

    [Test]
    public async Task Property_directive_forwards_build_properties_to_the_generator()
    {
        const string markdown = """
            <!-- example:property GoodbDatabases=PostgreSql -->
            ```goql
            module app;

            entity Lead {
              id: Uuid @primary;
              tenant_id: Uuid;

              rules {
                unique(tenant_id, id);
              }
            }

            entity Contract {
              id: Uuid @primary;
              tenant_id: Uuid;
              lead: Lead? by (tenant_id shared, id) @when_deleted(null);
            }
            ```
            """;

        var example = DocumentationExampleParser.Parse("docs/postgres.md", markdown).Examples[0];
        var problems = DocumentationExampleCompiler.Compile(example);

        await Assert.That(problems).IsEmpty();
    }

    [Test]
    public async Task Parser_reports_unclosed_html_comments_and_unclosed_fences()
    {
        const string unclosedComment = """
            <!-- example:goql
            entity User { id: Int @primary; }

            ```goql
            entity Post { id: Int @primary; }
            ```
            """;

        const string unclosedFence = """
            ```csharp
            public sealed class MissingClosingFence {}
            """;

        var commentErrors = DocumentationExampleParser.Parse("docs/c.md", unclosedComment).Errors;
        var fenceErrors = DocumentationExampleParser.Parse("docs/f.md", unclosedFence).Errors;

        await Assert.That(string.Join("\n", commentErrors)).Contains("unclosed HTML comment");
        await Assert.That(string.Join("\n", fenceErrors)).Contains("unclosed code fence");
    }

    [Test]
    public async Task Named_wrapped_block_reuses_wrapped_content_and_normalized_goml_convention()
    {
        const string markdown = """
            <!-- example:goql
            entity Writer { id: Int @primary; }
            -->
            <!-- example:name work_entity -->
            <!-- example:wrap
            entity Work {
              id: Int @primary;
              /* block */
            }
            -->
            ```goql
            writer: Writer @column("author_ref");
            ```

            <!-- example:goql
            entity Writer { id: Int @primary; }
            -->
            <!-- example:uses work_entity -->
            ```goql
            query works() {
              from w in Work
              select w
            }
            ```

            <!-- example:property build_property.GoodbNamingConvention=verbatim -->
            ```goml
            create module app;

            create entity Task {
              id: Int @primary;
            }
            ```
            """;

        var parsed = DocumentationExampleParser.Parse("docs/combined.md", markdown);

        await Assert.That(parsed.Errors).IsEmpty();
        await Assert.That(parsed.Examples).Count().IsEqualTo(3);

        var problems = parsed.Examples.SelectMany(DocumentationExampleCompiler.Compile).ToList();
        await Assert.That(problems).IsEmpty();
    }

    [Test]
    public async Task Unknown_uses_does_not_poison_line_number_of_later_dangling_directive()
    {
        const string markdown = """
            <!-- example:uses missing -->

            Some prose.

            <!-- example:goql
            entity Orphan { id: Int @primary; }
            -->

            More prose.
            """;

        var errors = DocumentationExampleParser.Parse("docs/lines.md", markdown).Errors;
        var joined = string.Join("\n", errors);

        await Assert
            .That(joined)
            .Contains("docs/lines.md:1: unknown example declaration 'missing'");

        await Assert
            .That(joined)
            .Contains(
                "docs/lines.md:5: example directive is not followed by a goql or goml code block."
            );
    }

    [Test]
    public async Task Scanner_ignores_inline_backtick_spans_and_parser_handles_case_and_validation_errors()
    {
        const string markdown = """
            ```goql``` is an inline code span, not a fence.

            <!-- example:wrap
            entity MissingPlaceholder { id: Int @primary; }
            -->
            <!-- example:wrap
            /* block */
            /* block */
            -->
            ```GoQL
            module app;
            entity User { id: Int @primary; }
            ```

            <!-- example:allow-warning ORM585 -->
            ```GOML
            create module app;
            ```

            <!-- example:goml
            create module app;
            -->
            ```goql
            module app;
            entity Item { id: Int @primary; }
            ```

            <!-- example:goql
            entity Item { id: Int @primary; }
            -->
            ```goml
            create module app;
            ```
            """;

        var parsed = DocumentationExampleParser.Parse("docs/edge.md", markdown);
        var parseErrors = string.Join("\n", parsed.Errors);

        await Assert.That(parseErrors).Contains("must contain '/* block */'");
        await Assert.That(parseErrors).Contains("must contain '/* block */' only once");
        await Assert.That(parsed.Examples).Count().IsEqualTo(4);

        var staleWarning = DocumentationExampleCompiler.Compile(parsed.Examples[1]);
        var goqlWithGoml = DocumentationExampleCompiler.Compile(parsed.Examples[2]);
        var gomlWithGoql = DocumentationExampleCompiler.Compile(parsed.Examples[3]);

        await Assert
            .That(string.Join("\n", staleWarning))
            .Contains("allowed warning 'ORM585' was not emitted");

        await Assert
            .That(string.Join("\n", goqlWithGoml))
            .Contains("cannot depend on goml declarations");

        await Assert
            .That(string.Join("\n", gomlWithGoql))
            .Contains("can only depend on goml declarations");
    }

    private static IReadOnlyList<string> DiscoverMarkdownPages()
    {
        return
        [
            .. Directory
                .EnumerateFiles(DocsFolder, "*.md", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(DocsFolder, path).Replace('\\', '/'))
                .Where(IsIncludedPage)
                .Order(StringComparer.Ordinal),
        ];
    }

    // Diagnostic trigger files under docs/diagnostics/examples/ intentionally fail compilation
    // and are verified by DiagnosticExamplesTests.
    private static bool IsIncludedPage(string relativePath)
    {
        var segments = relativePath.Split('/');

        if (segments.Any(segment => segment is "node_modules" or ".vitepress"))
        {
            return false;
        }

        return !relativePath.StartsWith("diagnostics/examples/", StringComparison.Ordinal);
    }
}
