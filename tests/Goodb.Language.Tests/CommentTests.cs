using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// `#` and `//` each begin a comment that ends with the line, and `/*` one that ends at the next `*/`, wherever a space
// may stand; none does inside a text.
public sealed class CommentTests
{
    private static readonly string[] Marks = ["#", "//"];
    private static readonly string[] Breaks = ["\n", "\r\n", "\r", "\u0085", "\u2028", "\u2029"];

    private const string Source = """
        module shop @schema("shop")

        scalar Code extending String @max_length(3)

        entity Order {
          id: Uuid @primary
          total: Decimal @check(total >= 0)
          code: Code?
          buyer: Customer

          rules {
            unique(code, buyer)
          }
        }

        entity Customer {
          id: Uuid @primary
          status: String @default("new")
          orders: List<Order>(order: total desc)
        }

        group orders {
          query by_total(least: Decimal, size: Int) {
            from o in Order
            where o.total / 2 > least
            order by o.total descending
            take size
            select { o.id; o.total }
          }
        }

        mutation add(total: Decimal, buyer: Uuid) {
          insert Order o { o.total = total;  o.buyer = buyer }
          returning o.id
        }
        """;

    [Test]
    [Arguments("#")]
    [Arguments("//")]
    public async Task A_comment_after_any_token_changes_nothing(string mark)
    {
        var commented = CommentedAfterEveryToken(
            Source,
            mark,
            breakBeforeTopLevelAnnotation: false
        );

        await Assert.That(TokensOf(commented)).IsEqualTo(TokensOf(Source));
        await Assert.That(ProblemsOf(Source)).IsEmpty();
        await Assert.That(ProblemsOf(commented)).IsEmpty();
    }

    [Test]
    [Arguments("#")]
    [Arguments("//")]
    public async Task A_comment_may_open_and_close_a_file(string mark)
    {
        var commented = $"{mark} first\n{Source}\n{mark} last, with no line break";

        await Assert.That(TokensOf(commented)).IsEqualTo(TokensOf(Source));
    }

    [Test]
    [Arguments("#")]
    [Arguments("//")]
    public async Task A_mark_of_comment_inside_a_text_is_text(string mark)
    {
        var text = $$"""
            module shop;

            entity Customer {
              id: Uuid @primary;
              site: String @default("a {{mark}} b"); {{mark}} "not a text
            }
            """;

        var schema = SchemaReader.Read("shop.goql", text, NamingConvention.SnakeCase);

        await Assert.That(schema.Diagnostics).IsEmpty();
        await Assert.That(schema.Entities[0].Properties[1].Default!.Text).IsEqualTo($"a {mark} b");
    }

    [Test]
    public async Task A_block_comment_after_any_token_changes_nothing()
    {
        var singleLine = CommentedAfterEveryToken(
            Source,
            "/* \"note' } ; # // /* */",
            breakBeforeTopLevelAnnotation: true
        );

        await Assert.That(TokensOf(singleLine)).IsEqualTo(TokensOf(Source));
        await Assert.That(ProblemsOf(singleLine)).IsEmpty();

        var multiLine = CommentedAfterEveryToken(
            Source,
            "/* \"note' } ;\n # // /* */",
            breakBeforeTopLevelAnnotation: false
        );

        await Assert.That(TokensOf(multiLine)).IsEqualTo(TokensOf(Source));
        await Assert.That(ProblemsOf(multiLine)).IsEmpty();
    }

    [Test]
    [Arguments("/**/")]
    [Arguments("/***/")]
    [Arguments("/* a * b / c **/")]
    [Arguments("/* /* */")]
    public async Task A_block_comment_ends_at_the_first_closing_mark(string comment)
    {
        var tokens = TokensOf($"a {comment} b");

        await Assert.That(tokens).IsEqualTo(TokensOf("a b"));
    }

    [Test]
    public async Task A_block_comment_does_not_nest()
    {
        var tokens = TokensOf("/* /* */ a */");

        await Assert.That(tokens).IsEqualTo(TokensOf("a */"));
    }

    [Test]
    public async Task A_mark_of_block_comment_inside_a_text_or_a_line_comment_is_text()
    {
        var text = """
            module shop

            entity Customer { // /* not opened
              id: Uuid @primary
              site: String @default("a /* b */ c")
              path: String @default("/*")
            }
            """;

        var schema = SchemaReader.Read("shop.goql", text, NamingConvention.SnakeCase);

        await Assert.That(schema.Diagnostics).IsEmpty();
        await Assert.That(schema.Entities[0].Properties[1].Default!.Text).IsEqualTo("a /* b */ c");
        await Assert.That(schema.Entities[0].Properties[2].Default!.Text).IsEqualTo("/*");
    }

    [Test]
    [Arguments("\n")]
    [Arguments("\r\n")]
    public async Task A_problem_after_a_block_comment_keeps_its_line_and_column(string lineBreak)
    {
        var text = string.Join(
            lineBreak,
            "module shop",
            "/* one",
            "   two",
            "*/ entity A { id: Uuid @primary; b: Missing; }"
        );

        var schema = SchemaReader.Read("shop.goql", text, NamingConvention.SnakeCase);
        var start = schema.Diagnostics.Single().Location!.LineSpan.Start;

        await Assert.That(start).IsEqualTo(new LinePosition(3, 36));
    }

    [Test]
    [Arguments("/*")]
    [Arguments("/* open")]
    [Arguments("/*/")]
    [Arguments("/* open *")]
    public async Task A_block_comment_that_is_not_closed_is_an_error_at_its_start(string comment)
    {
        var text = $"module shop\nentity A {{ id: Uuid @primary }}\n  {comment}\n";

        var problem = UnitParser.Parse("shop.goql", text, ModuleNames.None).Diagnostics.Single();

        await Assert.That(problem.Descriptor.Id).IsEqualTo("ORM001");
        await Assert.That(problem.Location!.LineSpan.Start).IsEqualTo(new LinePosition(2, 2));

        await Assert
            .That(problem.MessageArgs[0])
            .IsEqualTo("this comment is not closed; end it with '*/'");
    }

    // Whoever reads a schema alone is told, since what follows the '/*' was not read.
    [Test]
    public async Task A_schema_read_alone_is_told_of_a_comment_that_is_not_closed()
    {
        var text = "module shop;\nentity A { id: Uuid @primary; }\n  /* open\n";

        var schema = SchemaReader.Read("shop.goql", text, NamingConvention.SnakeCase);

        await Assert.That(schema.IsValid).IsFalse();

        await Assert
            .That(schema.Diagnostics.Single())
            .IsEqualTo(UnitParser.Parse("shop.goql", text, ModuleNames.None).Diagnostics.Single());
    }

    [Test]
    public async Task A_schema_read_alone_is_told_of_a_malformed_number()
    {
        var text = "module shop\nentity A { id: Int @primary; n: Int @max(5.) }\n";

        var schema = SchemaReader.Read("shop.goql", text, NamingConvention.SnakeCase);

        await Assert
            .That(schema.Diagnostics.Single())
            .IsEqualTo(UnitParser.Parse("shop.goql", text, ModuleNames.None).Diagnostics.Single());
    }

    // The line ends of C#: a file may use any of them.
    [Test]
    [MethodDataSource(nameof(LineBreaks))]
    public async Task A_line_comment_ends_where_the_line_does(string mark, string lineBreak)
    {
        var tokens = TokensOf($"a {mark} note{lineBreak}b");

        await Assert.That(tokens).IsEqualTo(TokensOf("a b"));
    }

    [Test]
    [MethodDataSource(nameof(LineBreaks))]
    public async Task A_problem_is_on_the_line_the_line_ends_make(string mark, string lineBreak)
    {
        var text = string.Join(
            lineBreak,
            $"module shop; {mark} one",
            "/* two",
            "three */",
            "  entity A { id: Uuid @primary; b: Missing }"
        );

        var schema = SchemaReader.Read("shop.goql", text, NamingConvention.SnakeCase);
        var start = schema.Diagnostics.Single().Location!.LineSpan.Start;

        await Assert.That(start).IsEqualTo(new LinePosition(3, 35));
    }

    [Test]
    public async Task Two_minus_signs_begin_no_comment()
    {
        var problems = ProblemsOf("module shop\n-- note\nentity A { id: Uuid @primary; }\n");

        await Assert.That(problems).Contains("ORM001");
    }

    private static string CommentedAfterEveryToken(
        string source,
        string mark,
        bool breakBeforeTopLevelAnnotation
    )
    {
        var tokens = Lexer.Tokenize(source).Where(x => x.Kind != TokenKind.EndOfFile).ToList();

        var comment =
            mark.StartsWith('/') && mark.Contains('*') ? $" {mark} " : $" {mark} \"note' }} ;\n";

        var depth = 0;
        var ends = new List<int>();

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];

            if (token.Kind == TokenKind.LeftBrace)
            {
                depth++;
            }
            else if (token.Kind == TokenKind.RightBrace && depth > 0)
            {
                depth--;
            }

            // Under 090, a line break before '@' at top level detaches the annotation (Rule 7), and a line break
            // before ';' turns a same-line separator into a stray semicolon on the next line.
            if (
                !breakBeforeTopLevelAnnotation
                && i + 1 < tokens.Count
                && (
                    tokens[i + 1].Kind == TokenKind.Semicolon
                    || (depth == 0 && tokens[i + 1].Kind == TokenKind.Parameter)
                )
            )
            {
                continue;
            }

            ends.Add(token.Start + token.Length);
        }

        ends.Reverse();

        return ends.Aggregate(source, (text, end) => text.Insert(end, comment));
    }

    private static string TokensOf(string text) =>
        string.Join(" ", Lexer.Tokenize(text).Select(x => $"{x.Kind}:{x.Text}"));

    private static string ProblemsOf(string text) =>
        string.Join(
            ",",
            SchemaReader
                .Read("shop.goql", text, NamingConvention.SnakeCase)
                .Diagnostics.Concat(
                    UnitParser.Parse("shop.goql", text, ModuleNames.None).Diagnostics
                )
                .Select(x => x.Descriptor.Id)
        );

    public static IEnumerable<(string Mark, string LineBreak)> LineBreaks() =>
        from mark in Marks
        from lineBreak in Breaks
        select (mark, lineBreak);
}
