using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>046: the root of a shape and each nested object name the type that they build.</summary>
public sealed class IntoShapeTests
{
    private const string Schema = """
        module app;

        entity Customer { id: Int @primary; name: String; nickname: String?; }

        entity Order {
          id: Int @primary;
          code: String;
          customer: Customer;
          referrer: Customer?;
          items: Set<Item>;
          spares: Set<Spare>;
          steps: List<Step>(order: [position]);
          notes: Bag<Note>;
          labels: Map<String, Label>(key: name);
        }

        entity Item { id: Int @primary; quantity: Int; order: Order; }

        entity Spare { id: Int @primary; quantity: Int; order: Order; }

        entity Step { id: Int @primary; position: Int; order: Order; }

        entity Note { id: Int @primary; text: String; order: Order; }

        entity Label { id: Int @primary; name: String; order: Order; rules { unique(order, name); } }
        """;

    private const string UserTypes = """
        namespace Domain;

        public sealed record Customer(int Id, string Name);

        public sealed record Item(int Id, int Quantity);

        public sealed record Step(int Id);

        public sealed record Note(string Text);

        public sealed record Label(string Name);
        """;

    private static string Query(string select) =>
        $$"""
            query order(id: Int) {
              from o in Order
              where o.id == id
              {{select}}
            }
            """;

    private static string Generated(string units) => Filled.Generated(Schema, units);

    private static string[] Diagnostics(string units) => Filled.Diagnostics(Schema, units);

    private static string[] Errors(string units, string userCode) =>
        [
            .. GeneratedCodeCompilation
                .Errors($"{Schema}\n{units}", userCode)
                .Select(x => x.Id)
                .Distinct(),
        ];

    [Test]
    public async Task The_root_and_each_nested_object_build_the_types_that_they_name()
    {
        var units = Query(
            """
            select o {
                id,
                customer: { id, name } into Domain.Customer,
                items: { id, quantity } into Domain.Item,
                steps: { id } into Domain.Step,
                notes: { text } into Domain.Note,
                labels: { name } into Domain.Label
              } into Domain.Order
            """
        );

        const string order = """
            public sealed record Order(
                int Id,
                Customer Customer,
                System.Collections.Generic.IReadOnlySet<Item> Items,
                System.Collections.Generic.IReadOnlyList<Step> Steps,
                System.Collections.Generic.IReadOnlyList<Note> Notes,
                System.Collections.Generic.IReadOnlyDictionary<string, Label> Labels);
            """;

        await Assert.That(Diagnostics(units)).IsEmpty();
        await Assert.That(Errors(units, $"{UserTypes}\n{order}")).IsEmpty();

        var generated = Generated(units);

        await Assert.That(generated).DoesNotContain("record OrderResult");
        await Assert.That(generated).Contains("new global::Domain.Order(Id: ");
        await Assert.That(generated).Contains("Customer: new global::Domain.Customer(Id: ");
    }

    [Test]
    public async Task A_node_without_into_keeps_its_record_beside_one_that_has_it()
    {
        var units = Query(
            """
            select o {
                customer: { name } into Domain.Named,
                referrer: { name }
              }
            """
        );

        var generated = Generated(units);

        await Assert
            .That(generated)
            .Contains(
                "public sealed partial record OrderResult(global::Domain.Named Customer, OrderResultReferrer? Referrer);"
            );
        await Assert.That(generated).Contains("record OrderResultReferrer(string Name)");
        await Assert.That(generated).DoesNotContain("record OrderResultCustomer");
        await Assert
            .That(Errors(units, "namespace Domain; public sealed record Named(string Name);"))
            .IsEmpty();
    }

    [Test]
    public async Task Into_on_the_root_leaves_the_nested_objects_their_records()
    {
        var units = Query("select o { id, customer: { name } } into Domain.Order");

        await Assert
            .That(
                Errors(
                    units,
                    """
                    namespace Domain;

                    public sealed record Order(
                        int Id,
                        global::Schema.App.OrderResultCustomer Customer);
                    """
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task An_optional_reference_gives_null_to_its_type()
    {
        var units = Query("select o { referrer: { id, name } into Domain.Customer }");

        await Assert
            .That(Generated(units))
            .Contains("record OrderResult(global::Domain.Customer? Referrer)");
        await Assert.That(Errors(units, UserTypes)).IsEmpty();
    }

    [Test]
    public async Task A_nested_object_of_a_nested_object_names_its_type_too()
    {
        var units = """
            query items() {
              from i in Item
              select i { id, order: { code, customer: { id, name } into Domain.Customer } }
            }
            """;

        await Assert.That(Errors(units, UserTypes)).IsEmpty();
    }

    [Test]
    [Arguments("public sealed record Item(int Id, int Quantity);")]
    [Arguments("public readonly record struct Item(int Id, int Quantity);")]
    [Arguments(
        """
            public sealed class Item(int Id, int Quantity)
            {
                public int Id { get; } = Id;
                public int Quantity { get; } = Quantity;
            }
            """
    )]
    public async Task A_set_compares_a_type_of_the_user_by_the_properties_of_the_key(string type)
    {
        var units = Query("select o { items: { id, quantity } into Domain.Item }");

        await Assert.That(Errors(units, $"namespace Domain;\n{type}")).IsEmpty();
        await Assert.That(Generated(units)).Contains("a0.Equals(b0)");
    }

    [Test]
    public async Task A_type_of_a_set_without_the_property_of_the_key_is_a_csharp_error()
    {
        var units = Query("select o { items: { id, quantity } into Domain.Item }");

        const string type = """
            namespace Domain;

            public sealed class Item
            {
                public Item(int Id, int Quantity) { }
            }
            """;

        await Assert.That(Errors(units, type)).IsEquivalentTo(["CS0117"]);
    }

    [Test]
    public async Task A_member_that_the_type_does_not_declare_is_a_csharp_error()
    {
        var units = Query("select o { customer: { id, name } into Domain.Customer }");

        await Assert
            .That(Errors(units, "namespace Domain; public sealed record Customer(int Id);"))
            .IsEquivalentTo(["CS1739"]);
    }

    [Test]
    public async Task Two_sets_of_one_type_in_one_shape_compile()
    {
        var units = Query(
            """
            select o {
                items: { id, quantity } into Domain.Item,
                spares: { id, quantity } into Domain.Item
              }
            """
        );

        await Assert.That(Errors(units, UserTypes)).IsEmpty();
    }

    [Test]
    public async Task A_query_in_parentheses_builds_the_type_that_it_names()
    {
        var units = Query(
            """
            select {
                shaped = (from i in o.items select i { id, quantity } into Domain.Item),
                composed = (from s in o.steps select { id = s.id } into Domain.Step)
              } into Domain.Both
            """
        );

        const string both = """
            public sealed record Both(
                System.Collections.Generic.IReadOnlyList<Item> Shaped,
                System.Collections.Generic.IReadOnlyList<Step> Composed);
            """;

        await Assert.That(Diagnostics(units)).IsEmpty();
        await Assert.That(Errors(units, $"{UserTypes}\n{both}")).IsEmpty();
        await Assert.That(Generated(units)).DoesNotContain("record OrderResult");
    }

    [Test]
    public async Task A_let_of_a_query_that_a_member_reads_builds_the_type()
    {
        var units = Query(
            """
            let found = (from i in o.items select i { id, quantity } into Domain.Item)
              select { found = found }
            """
        );

        await Assert.That(Diagnostics(units)).IsEmpty();
        await Assert.That(Errors(units, UserTypes)).IsEmpty();
    }

    [Test]
    public async Task A_query_of_a_group_takes_into()
    {
        var units = """
            group orders {
              query one(id: Int) {
                from o in Order
                where o.id == id
                select o { customer: { id, name } into Domain.Customer }
              }
            }
            """;

        await Assert.That(Errors(units, UserTypes)).IsEmpty();
    }

    [Test]
    public async Task A_type_named_as_the_record_of_the_query_would_be_compiles()
    {
        var units = Query("select o { id } into Schema.App.OrderResult");

        await Assert
            .That(Errors(units, "namespace Schema.App; public sealed record OrderResult(int Id);"))
            .IsEmpty();
    }

    [Test]
    public async Task The_statements_are_those_of_the_shape_without_into()
    {
        const string plain =
            "select o { id, customer: { id, name }, items: { id, quantity }, labels: { name } }";
        const string typed =
            "select o { id, customer: { id, name } into A.C, items: { id, quantity } into A.I, labels: { name } into A.L } into A.O";

        await Assert.That(Statements(Query(typed))).IsEquivalentTo(Statements(Query(plain)));
    }

    [Test]
    [Arguments("select o into Domain.Order")]
    [Arguments("select { o.id, o.code } into Domain.Order")]
    [Arguments("select { codes = (from i in o.items select i.id into Domain.Item) }")]
    [Arguments("select { codes = (from i in o.items select i into Domain.Item) }")]
    [Arguments("select { codes = (from i in o.items select { i.id } into Domain.Item) }")]
    public async Task Into_after_what_builds_no_object_of_named_members_is_refused(string select)
    {
        var diagnostics = Diagnostics(Query(select));

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM059 ");
    }

    [Test]
    public async Task Into_after_one_member_of_the_elements_is_refused()
    {
        var diagnostics = Diagnostics(Query("select o { notes: text into Domain.Note }"));

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM400 ");
        await Assert.That(diagnostics[0]).Contains("'notes'");
    }

    [Test]
    [Arguments("select { n = (from i in o.items select i { id } into Domain.Item).Count() }")]
    [Arguments("select { n = (from i in o.items select i { id } into Domain.Item).Any() }")]
    [Arguments(
        "let unread = (from i in o.items select i { id } into Domain.Item)\n  select { id = o.id }"
    )]
    [Arguments(
        "where (from i in o.items select i { id } into Domain.Item).Count() > 0\n  select o { id }"
    )]
    [Arguments("select { n = (from i in o.items select i { order: { code } into A.B }).Count() }")]
    [Arguments(
        "let unread = (from i in o.items select i { order: { code } into A.B })\n  select { id = o.id }"
    )]
    public async Task Into_in_a_query_that_builds_no_member_of_the_result_is_refused(string rest)
    {
        var diagnostics = Diagnostics(Query(rest));

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM401 ");
    }

    [Test]
    public async Task A_refused_into_that_two_members_read_is_said_once()
    {
        var units = Query(
            """
            let codes = (from i in o.items select i.id into Domain.Item)
              select { one = codes, other = codes }
            """
        );

        await Assert.That(Diagnostics(units)).Count().IsEqualTo(1);
    }

    [Test]
    [Arguments("public sealed record Tag(string Code, Owner? Owner);")]
    [Arguments("public readonly record struct Tag(string Code, Owner Owner);")]
    public async Task A_struct_on_the_way_to_the_key_compiles_also_when_the_type_declares_it_as_nullable(
        string tag
    )
    {
        const string schema = """
            module app;

            entity Owner { id: Int @primary; }

            entity Box { id: Int @primary; tags: Set<Tag>; }

            entity Tag { code: String; owner: Owner; box: Box; rules { primary(owner, code); } }
            """;

        const string units = """
            query boxes() {
              from b in Box
              select b { tags: { code, owner: { id } into Domain.Owner } into Domain.Tag }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(
            $"{schema}\n{units}",
            $"namespace Domain; public readonly record struct Owner(int Id); {tag}"
        );

        await Assert.That(Filled.Diagnostics(schema, units)).IsEmpty();
        await Assert.That(errors.Select(x => x.Id)).IsEmpty();
    }

    [Test]
    public async Task A_key_that_the_type_declares_as_nullable_gives_no_warning()
    {
        const string schema = """
            module app;

            entity Box { id: Int @primary; tags: Set<Tag>(key: code); }

            entity Tag { id: Int @primary; code: String; box: Box; rules { unique(box, code); } }
            """;

        var units = """
            query boxes() {
              from b in Box
              select b { tags: { code } into Domain.Tag }
            }
            """;

        var warnings = GeneratedCodeCompilation.Errors(
            $"{schema}\n{units}",
            "#nullable enable\nnamespace Domain; public sealed record Tag(string? Code);",
            "CS8602",
            "CS8604"
        );

        await Assert.That(warnings).IsEmpty();
    }

    [Test]
    public async Task No_record_of_the_result_is_held_where_the_root_names_a_type()
    {
        const string schema = """
            module app;

            entity A { id: Int @primary; }

            entity AllResult { id: Int @primary; }
            """;

        const string units = """
            query all() {
              from a in A
              select a { id } into Domain.Row
            }
            """;

        await Assert.That(Filled.Diagnostics(schema, units)).IsEmpty();
    }

    [Test]
    public async Task A_refused_into_after_one_member_in_a_let_that_two_members_read()
    {
        var units = Query(
            """
            let found = (from o2 in Order select o2 { notes: text into Domain.Item })
              select { one = found, other = found }
            """
        );

        var diagnostics = Diagnostics(units);

        await Assert
            .That(diagnostics.Count(x => x.StartsWith("ORM400 ", System.StringComparison.Ordinal)))
            .IsEqualTo(1);
    }

    [Test]
    [Arguments("select a { b: { id }, into }")]
    [Arguments("select a { b: { id } into }")]
    public async Task A_member_called_into_that_no_name_follows_is_a_member_still(string select)
    {
        const string schema = """
            module app;

            entity A { id: Int @primary; into: String; b: B; }

            entity B { id: Int @primary; }
            """;

        var units = $$"""
            query all() {
              from a in A
              {{select}}
            }
            """;

        await Assert.That(Filled.Diagnostics(schema, units)).IsEmpty();
        await Assert.That(Filled.Generated(schema, units)).Contains("string Into");
    }

    private static string[] Statements(string units) =>
        [
            .. Generated(units)
                .Split('\n')
                .Where(x => x.Contains("SELECT ", System.StringComparison.Ordinal))
                .Select(x => x.Trim()),
        ];
}
