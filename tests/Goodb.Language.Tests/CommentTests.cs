using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// `#` and `//` each begin a comment that ends with the line, wherever a space may stand; neither does inside a text.
public sealed class CommentTests
{
    private const string Source = """
        @schema("shop")
        module shop;

        @max_length(3)
        scalar Code extending String;

        @check(total >= 0)
        @unique(code, buyer)
        entity Order {
          @primary id: Uuid;
          total: Decimal;
          code: Code?;
          buyer: Customer;
        }

        entity Customer {
          @primary id: Uuid;
          @default("new") status: String;
          @order_by(total desc) orders: List<Order>;
        }

        group orders {
          query by_total(least: Decimal, size: Int) {
            from o in Order
            where o.total / 2 > least
            order by o.total descending
            take size
            select { o.id, o.total }
          }
        }

        mutation add(total: Decimal, buyer: Uuid) {
          insert Order o { o.total = total  o.buyer = buyer }
          returning o.id
        }
        """;

    [Test]
    [Arguments("#")]
    [Arguments("//")]
    public async Task A_comment_after_any_token_changes_nothing(string mark)
    {
        var commented = CommentedAfterEveryToken(Source, mark);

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
              @primary id: Uuid;
              @default("a {{mark}} b") site: String; {{mark}} "not a text
            }
            """;

        var schema = SchemaReader.Read("shop.goql", text, NamingConvention.SnakeCase);

        await Assert.That(schema.Diagnostics).IsEmpty();
        await Assert.That(schema.Entities[0].Properties[1].Default!.Text).IsEqualTo($"a {mark} b");
    }

    [Test]
    public async Task Two_minus_signs_begin_no_comment()
    {
        var problems = ProblemsOf("module shop;\n-- note\nentity A { @primary id: Uuid; }\n");

        await Assert.That(problems).Contains("ORM001");
    }

    private static string CommentedAfterEveryToken(string source, string mark)
    {
        var ends = Lexer
            .Tokenize(source)
            .Where(x => x.Kind != TokenKind.EndOfFile)
            .Select(x => x.Start + x.Length)
            .Reverse();

        return ends.Aggregate(source, (text, end) => text.Insert(end, $" {mark} \"note' }} ;\n"));
    }

    private static string TokensOf(string text) =>
        string.Join(" ", Lexer.Tokenize(text).Select(x => $"{x.Kind}:{x.Text}"));

    private static string ProblemsOf(string text) =>
        string.Join(
            ",",
            SchemaReader
                .Read("shop.goql", text, NamingConvention.SnakeCase)
                .Diagnostics.Concat(UnitParser.Parse("shop.goql", text).Diagnostics)
                .Select(x => x.Descriptor.Id)
        );
}
