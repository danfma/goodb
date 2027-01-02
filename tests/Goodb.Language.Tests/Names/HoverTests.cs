using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Hovers;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

public sealed class HoverTests
{
    private const string Schema = """
        module shop

        // Who buys.
        // Two lines.
        @table("customers")
        entity Customer {
            id: Uuid @primary
            /* The address. */
            email: String @column("mail") @unique
            orders: Set<Order>
            tags: Set<String>
        }

        trait Dated {
            created: DateTime?
        }

        entity Order extending Dated {
            id: Uuid @primary
            buyer: Customer
        }

        scalar Code extending String @max_length(3)
        alias Money = Decimal
        """;

    private const string Units = """
        module shop

        // Finds one.
        query by_email(email: String, limit: Int? = null) {
            from c in Customer
            let address = c.email
            where address == email
            order by c.email
            take limit when limit
            select c
        }

        mutation place(who: Uuid) {
            with placed = (insert Order o { o.id = who; o.buyer.id = who })
            update Customer c where c.id == who set { c.email = "x" }
        }
        """;

    [Test]
    [Arguments("String(8)", "varchar(8)")]
    [Arguments("Decimal(10, 2)", "numeric(10,2)")]
    [Arguments("Uuid @postgres::column_type(\"text\")", "text")]
    [Arguments("String", null)]
    public async Task A_member_shows_the_type_that_its_column_is_given(string type, string? column)
    {
        var schema = $"module shop; entity E {{ id: Int @primary; code: {type} }}";

        var hover = HoverOn(schema, "code:");

        await Assert.That(hover.Places.Single().ColumnType).IsEqualTo(column);
    }

    [Test]
    public async Task An_entity_shows_what_is_written_and_the_comments_above_it()
    {
        var hover = HoverOn(Schema, "Customer {");

        await Assert
            .That(hover.Declaration!)
            .StartsWith("@table(\"customers\")\nentity Customer {");

        await Assert.That(hover.Declaration!).EndsWith("tags: Set<String>\n}");
        await Assert.That(hover.Comment).IsEqualTo("Who buys.\nTwo lines.");
    }

    // Feature 069: a policy of one command is part of what is written of an entity.
    [Test]
    public async Task An_entity_shows_the_commands_of_its_policies()
    {
        const string policed = """
            module shop

            session tenant_id: Uuid

            entity Note {
                id: Uuid @primary
                tenant_id: Uuid

                rules {
                  postgres::policy(tenant_id == session.tenant_id)
                  postgres::policy(true, to: "janitor", for: "delete")
                }
            }
            """;

        var hover = HoverOn(policed, "Note {");

        await Assert.That(hover.Declaration!).Contains("to: \"janitor\", for: \"delete\")");
    }

    [Test]
    public async Task A_member_names_its_column()
    {
        var hover = HoverOn(Schema, "email:");

        await Assert.That(hover.Declaration).IsEqualTo("email: String @column(\"mail\") @unique");
        await Assert.That(hover.Comment).IsEqualTo("The address.");
        await Assert.That(Told(hover.Places)).IsEqualTo("Customer shop.customers.mail");
    }

    [Test]
    public async Task A_member_of_a_trait_names_the_column_of_each_entity_that_has_it()
    {
        var hover = HoverOn(Schema, "created:");

        await Assert.That(Told(hover.Places)).IsEqualTo("Order shop.order.created");
    }

    [Test]
    public async Task A_collection_of_entities_names_the_column_that_points_back()
    {
        var hover = HoverOn(Schema, "orders:");

        await Assert.That(Told(hover.Places)).IsEqualTo("Order.buyer shop.order.buyer_id");
        await Assert.That(hover.Places[0].IsOfElements).IsTrue();
    }

    [Test]
    public async Task A_scalar_and_an_alias_show_their_declaration()
    {
        await Assert
            .That(HoverOn(Schema, "Code extending").Declaration)
            .IsEqualTo("scalar Code extending String @max_length(3)");

        await Assert
            .That(HoverOn(Schema, "Money =").Declaration)
            .IsEqualTo("alias Money = Decimal");
    }

    [Test]
    public async Task A_declaration_without_its_semicolon_ends_before_the_next_one()
    {
        const string units = """
            module shop

            @table("others")
            entity Other { id: Int @primary }

            scalar Short extending String @max_length(3)

            @table("more")
            entity More { id: Int @primary }

            alias Amount = Decimal

            @table("last")
            entity Last { id: Int @primary }
            """;

        await Assert.That(HoverOn(units, "shop").Declaration).IsEqualTo("module shop");

        await Assert
            .That(HoverOn(units, "Short").Declaration)
            .IsEqualTo("scalar Short extending String @max_length(3)");

        await Assert.That(HoverOn(units, "Amount").Declaration).IsEqualTo("alias Amount = Decimal");
    }

    [Test]
    public async Task An_entity_declared_twice_shows_the_column_of_the_first_declaration_alone()
    {
        const string twice = """
            module shop

            entity Customer {
              id: Uuid @primary
              nickname: String
            }
            """;

        await Assert.That(HoverOn(twice, "nickname").Places).IsEmpty();
    }

    [Test]
    public async Task A_query_shows_its_signature()
    {
        var hover = HoverOn(Units, "by_email(");

        await Assert
            .That(hover.Declaration)
            .IsEqualTo("query by_email(email: String, limit: Int? = null)");

        await Assert.That(hover.Comment).IsEqualTo("Finds one.");

        await Assert
            .That(hover.Signature)
            .IsEqualTo(
                "public global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<Customer>> ByEmail(string email, int? limit = default, global::System.Threading.CancellationToken cancellationToken = default)"
            );
    }

    [Test]
    public async Task A_stream_query_shows_its_signature()
    {
        const string units = """
            module shop

            entity Customer { id: Uuid @primary; email: String }

            stream query all_customers() { from c in Customer select c }
            """;

        var hover = HoverOn(units, "all_customers(");

        await Assert.That(hover.Declaration).IsEqualTo("stream query all_customers()");

        await Assert
            .That(hover.Signature)
            .IsEqualTo(
                "public global::System.Collections.Generic.IAsyncEnumerable<Customer> AllCustomers(global::System.Threading.CancellationToken cancellationToken = default)"
            );
    }

    [Test]
    public async Task A_plain_insert_without_returning_shows_ValueTask_int_signature()
    {
        const string units = """
            module shop

            entity Customer { id: Uuid @primary; email: String }

            mutation add_customer(id: Uuid, email: String) {
              insert Customer c { c.id = id; c.email = email }
            }
            """;

        var hover = HoverOn(units, "add_customer(");

        await Assert
            .That(hover.Signature)
            .IsEqualTo(
                "public async global::System.Threading.Tasks.ValueTask<int> AddCustomer(global::System.Guid id, string email, global::System.Threading.CancellationToken cancellationToken = default)"
            );
    }

    [Test]
    public async Task A_query_without_from_shows_its_signature()
    {
        const string units = """
            module shop
            function folded(value: String): String? = "lower"
            query fold(text: String) { select folded(text) }
            query both(text: String) { select { a = folded(text); b = folded(text) } }
            """;

        await Assert
            .That(HoverOn(units, "fold(").Signature)
            .IsEqualTo(
                "public async global::System.Threading.Tasks.ValueTask<string?> Fold(string text, global::System.Threading.CancellationToken cancellationToken = default)"
            );

        await Assert
            .That(HoverOn(units, "both(").Signature)
            .IsEqualTo(
                "public async global::System.Threading.Tasks.ValueTask<BothResult> Both(string text, global::System.Threading.CancellationToken cancellationToken = default)"
            );
    }

    [Test]
    public async Task A_list_insert_with_returning_shows_its_ValueTask_list_signature()
    {
        const string units = """
            module shop
            entity Tag { id: Int @primary; name: String }
            record NewTag { id: Int; name: String }
            mutation add_tags(tags: List<NewTag>) {
                insert Tag t from row in tags { t.id = row.id; t.name = row.name }
                returning t
            }
            """;

        await Assert
            .That(HoverOn(units, "add_tags(").Signature)
            .IsEqualTo(
                "public async global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<Tag>> AddTags(global::System.Collections.Generic.IReadOnlyList<global::Sample.Shop.NewTag> tags, global::System.Threading.CancellationToken cancellationToken = default)"
            );
    }

    [Test]
    public async Task A_several_results_query_without_from_shows_its_ValueTask_signature_and_let_types()
    {
        const string units = """
            module shop

            query order_count(buyer: Uuid) {
                select count(from o in Order where o.buyer.id == buyer)
            }

            query orders_page(buyer: Uuid, offset: Int? = null) {
                let matching = (from o in Order where o.buyer.id == buyer select o)
                select {
                    items = (from o in Order where o.buyer.id == buyer order by o.id skip offset when offset take 10 select o { id })
                    total = count(matching)
                }
            }
            """;

        await Assert
            .That(HoverOn(units, "order_count(").Signature)
            .IsEqualTo(
                "public async global::System.Threading.Tasks.ValueTask<int> OrderCount(global::System.Guid buyer, global::System.Threading.CancellationToken cancellationToken = default)"
            );

        await Assert
            .That(HoverOn(units, "orders_page(").Signature)
            .IsEqualTo(
                "public async global::System.Threading.Tasks.ValueTask<OrdersPageResult> OrdersPage(global::System.Guid buyer, int? offset = default, global::System.Threading.CancellationToken cancellationToken = default)"
            );

        await Assert.That(HoverOn(units, "matching =").Type).IsEqualTo("a collection");
        await Assert.That(HoverOn(units, "o in Order").Type).IsEqualTo("Order");
    }

    [Test]
    public async Task A_function_of_the_database_shows_its_declaration_where_it_is_called()
    {
        const string units = """
            module shop

            // Without its case.
            function folded(value: String?): String = postgres::"lower", sqlite::"lower"
            query q(text: String) { select shop.folded(text) }
            """;

        var called = HoverOn(units, "folded(text)");
        var module = HoverOn(units, "shop.");

        await Assert
            .That(called.Declaration)
            .IsEqualTo(
                "function folded(value: String?): String = postgres::\"lower\", sqlite::\"lower\""
            );

        await Assert.That(called.Comment).IsEqualTo("Without its case.");
        await Assert.That(module.Declaration).IsEqualTo("module shop");
        await Assert.That(HoverOn(units, "value:").Type).IsEqualTo("String?");
        await Assert.That(HoverOn(units, "value:").Declaration).IsEqualTo("value: String?");
    }

    [Test]
    public async Task A_pure_function_shows_that_it_is()
    {
        var units = """
            module shop
            @pure
            function folded(value: String): String = "lower"
            query q(text: String) { select folded(text) }
            """;

        await Assert
            .That(HoverOn(units, "folded(text)").Declaration)
            .IsEqualTo("@pure\nfunction folded(value: String): String = \"lower\"");
    }

    [Test]
    public async Task The_annotation_of_a_member_that_the_table_keeps_says_what_it_does()
    {
        const string units = """
            module shop
            extension Order { size @stored { 1 } }
            query q() { from o in Order select { o.size } }
            """;

        var annotation = HoverOn(units, "stored");

        await Assert.That(annotation.Declaration).IsEqualTo("@stored");
        await Assert.That(annotation.Comment).Contains("GENERATED ALWAYS AS (...) STORED");

        await Assert.That(HoverOn(units, "size }").Declaration).Contains("size @stored");
    }

    [Test]
    public async Task A_function_that_a_default_calls_shows_its_declaration()
    {
        var units = """
            module shop

            function new_code(prefix: String): String = "public.new_code"
            entity Ticket { id: Int @primary; code: String @default(new_code("A")) }
            """;

        await Assert
            .That(HoverOn(units, "new_code(\"A\")").Declaration)
            .IsEqualTo("function new_code(prefix: String): String = \"public.new_code\"");
    }

    [Test]
    [Arguments("p: Int?", "Int?")]
    [Arguments("p: Int = 20", "Int = 20")]
    [Arguments("p: Int? = -1", "Int? = -1")]
    [Arguments("p: Int = \"x\"", "Int")]
    [Arguments("p: String = \"a \\\"b\\\"\"", "String = \"a \\\"b\\\"\"")]
    [Arguments("p: List<Int>? = null", "List<Int>? = null")]
    public async Task A_parameter_shows_what_it_is_when_left_out(string parameter, string type)
    {
        var units =
            "module app\nentity Book { id: Int @primary }\n"
            + $"query q({parameter}) {{ from b in Book select b }}";

        await Assert.That(HoverOn(units, "p: ").Type).IsEqualTo(type);
    }

    [Test]
    public async Task A_parameter_a_let_and_a_with_show_their_type()
    {
        await Assert.That(HoverOn(Units, "address == email", 0, "email").Type).IsEqualTo("String");
        await Assert.That(HoverOn(Units, "limit: ").Type).IsEqualTo("Int? = null");
        await Assert.That(HoverOn(Units, "address = ").Type).IsEqualTo("String");

        await Assert
            .That(HoverOn(Units, "address = ").Declaration)
            .IsEqualTo("let address = c.email");

        await Assert.That(HoverOn(Units, "placed = ").Type).IsEqualTo("Order");

        await Assert
            .That(HoverOn(Units, "placed = ").Declaration)
            .IsEqualTo("placed = (insert Order o { o.id = who; o.buyer.id = who })");
    }

    [Test]
    public async Task A_row_alias_shows_its_entity()
    {
        var hover = HoverOn(Units, "c in Customer");

        await Assert.That(hover.Type).IsEqualTo("Customer");
        await Assert.That(hover.Declaration).IsEqualTo("c in Customer");
    }

    // Feature 128: the row of a list has a name that nobody wrote, and the rows of its queries have theirs.
    [Test]
    public async Task A_list_of_queries_gives_no_name_to_its_first_word()
    {
        const string units = """
            module shop
            query q() {
                from o in Order select { o.id }
                also from c in Customer select { c.id }
            }
            """;

        await Assert.That(Ask(units, "from o in", 0, null)).IsNull();
        await Assert.That(HoverOn(units, "o in Order").Type).IsEqualTo("Order");
        await Assert.That(HoverOn(units, "c in Customer").Type).IsEqualTo("Customer");
    }

    // Feature 098.
    [Test]
    public async Task A_row_of_several_queries_shows_their_members()
    {
        const string units = """
            module shop
            query q() {
                let orders = (from o in Order select { o.id; o.created })
                from e in (orders also from c in Customer select { c.id; created = null })
                order by e.created
                select { e.id; n = count(from x in orders where x.id == e.id) }
            }
            """;

        await Assert
            .That(HoverOn(units, "e.created").Type)
            .IsEqualTo("{ id: Uuid; created: DateTime? }");

        await Assert
            .That(HoverOn(units, "x.id ").Type)
            .IsEqualTo("{ id: Uuid; created: DateTime? }");

        await Assert
            .That(HoverOn(units, "e.created", 0, "created").Declaration)
            .IsEqualTo("created: DateTime?");

        await Assert.That(HoverOn(units, "orders also").Kind).IsEqualTo(NameKind.Let);
    }

    // 'name.each.member' is the long form of a source of queries (098), whose row 'each' is.
    [Test]
    public async Task The_word_each_of_a_named_query_shows_its_members()
    {
        const string units = """
            module shop
            query q() {
                let placed = (from o in Order select { o.id; o.created })
                select { last = max(placed.each.created) }
            }
            """;

        var hover = HoverOn(units, "each.created");

        await Assert.That(hover.Type).IsEqualTo("{ id: Uuid; created: DateTime? }");
        await Assert.That(hover.Kind).IsEqualTo(NameKind.RowAlias);
    }

    [Test]
    [Arguments("c.orders.each.id", "Order", "c.orders.each")]
    [Arguments("c.orders.each.size", "Order", "c.orders.each")]
    [Arguments("(c.orders.each.size)", "Order", "c.orders.each")]
    [Arguments("placed.each.size", "Order", "placed.each")]
    public async Task The_word_each_shows_the_collection_and_the_entity_of_its_items(
        string argument,
        string type,
        string declaration
    )
    {
        var units = $$"""
            module shop
            extension Order { size { 1 } }
            query q() {
                from c in Customer
                let placed = (from o in c.orders select o)
                select { last = max({{argument}}) }
            }
            """;

        var hover = HoverOn(units, "each.");

        await Assert.That(hover.Kind).IsEqualTo(NameKind.RowAlias);
        await Assert.That(hover.Type).IsEqualTo(type);
        await Assert.That(hover.Declaration).IsEqualTo(declaration);
    }

    [Test]
    public async Task The_word_each_of_a_group_shows_the_group_and_its_entity()
    {
        const string units = """
            module shop
            extension Order { size { 1 } }
            query q() {
                from o in Order
                group o by o.buyer into g
                select { g.buyer; all = sum(g.each.size) }
            }
            """;

        var hover = HoverOn(units, "each.size");

        await Assert.That(hover.Type).IsEqualTo("Order");
        await Assert.That(hover.Declaration).IsEqualTo("g.each");
    }

    [Test]
    public async Task A_row_that_a_lock_names_shows_its_entity()
    {
        const string units = """
            module shop
            query q() {
                from o in Order
                join c in o.buyer
                order by o.id
                lock c to delete skip locked lock o to delete skip locked
                select o
            }
            """;

        await Assert.That(HoverOn(units, "c to delete").Type).IsEqualTo("Customer");
        await Assert.That(HoverOn(units, "o to delete").Declaration).IsEqualTo("o in Order");
    }

    [Test]
    public async Task A_row_that_a_join_reaches_by_a_path_shows_its_entity()
    {
        const string units = """
            module shop
            query q() {
                from o in Order
                left join c in o.buyer on c.email != "a"
                select { o.id; c?.email }
            }
            """;

        var row = HoverOn(units, "c?.email");
        var start = HoverOn(units, "o.buyer on");
        var reference = HoverOn(units, "o.buyer on", 0, "buyer");

        await Assert.That(row.Type).IsEqualTo("Customer");
        await Assert.That(row.Declaration).IsEqualTo("left join c in o.buyer on c.email != \"a\"");
        await Assert.That(start.Type).IsEqualTo("Order");
        await Assert.That(reference.Kind).IsEqualTo(NameKind.Member);
        await Assert.That(reference.Declaration).IsEqualTo("buyer: Customer");
    }

    [Test]
    public async Task A_group_alias_and_group_keys_show_their_declarations_and_types()
    {
        const string units = """
            module shop
            query totals() {
                from o in Order
                group o by owner = o.buyer, o.id into g
                select {
                    g.owner
                    g.id
                    n = count(g)
                }
            }
            """;

        var groupHover = HoverOn(units, "count(g)", 0, "g");
        var namedKeyHover = HoverOn(units, "g.owner", 0, "owner");
        var pathKeyHover = HoverOn(units, "g.id", 0, "id");

        await Assert.That(groupHover.Kind).IsEqualTo(NameKind.GroupAlias);

        await Assert
            .That(groupHover.Declaration)
            .IsEqualTo("group o by owner = o.buyer, o.id into g");

        await Assert
            .That(groupHover.Type)
            .IsEqualTo("group of Order by (owner: Customer, id: Uuid)");

        await Assert.That(namedKeyHover.Kind).IsEqualTo(NameKind.GroupKey);
        await Assert.That(namedKeyHover.Declaration).IsEqualTo("owner = o.buyer");
        await Assert.That(namedKeyHover.Type).IsEqualTo("Customer");

        await Assert.That(pathKeyHover.Kind).IsEqualTo(NameKind.Member);
        await Assert.That(pathKeyHover.Declaration).IsEqualTo("id: Uuid @primary");
    }

    [Test]
    public async Task A_file_with_a_syntax_error_answers_for_what_was_read()
    {
        var broken = Units + "\nquery broken( {";

        await Assert.That(HoverOn(broken, "address = ").Type).IsEqualTo("String");
    }

    [Test]
    public async Task What_no_file_declares_has_nothing_to_show()
    {
        await Assert.That(Ask(Schema, "Uuid @primary", 0, null)).IsNull();
    }

    // Feature 070: a block says what its mode sends.
    [Test]
    [Arguments("atomic {", "BEGIN goes with the statements")]
    [Arguments("atomic(mode: \"checkpoint\")", "a SAVEPOINT goes with the statements")]
    public async Task A_block_says_what_its_mode_sends(string block, string sent)
    {
        const string Blocks = """
            module shop

            mutation place(who: Uuid) {
                atomic {
                    insert Order o { o.id = who; o.buyer.id = who }
                }
                atomic(mode: "checkpoint") {
                    delete Order o where o.id == who
                }
            }
            """;

        var hover = HoverOn(Blocks, block);

        await Assert.That(hover.Comment!).Contains(sent);
    }

    // The units are of a valid project, so that each has its plan.
    [Test]
    public async Task The_project_of_these_tests_is_valid()
    {
        var project = ProjectCheck.Run(
            [new("/sample/schema.goql", Schema), new("/sample/units.goql", Units)],
            RepositoryProjects.Settings
        );

        await Assert
            .That(
                string.Join(
                    "\n",
                    project.Diagnostics.Select(x => x.Descriptor.Id + " " + x.Message)
                )
            )
            .IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments("id: Uuid @primary; /* about id\n   more */\n", null)]
    [Arguments("id: Uuid @primary;\n    /* about\n       name */\n", "about\nname")]
    [Arguments("/* a */ id: Uuid @primary; /* b */\n", null)]
    [Arguments("/* a */ id: Uuid @primary; /* b\n   c */\n", null)]
    [Arguments("id: Uuid @primary;\n    /* every a/*\n     * of them */\n", "every a/*\nof them")]
    [Arguments("id: Uuid @primary;\n    // first\n    /* a */ /* b */\n", "first\na\nb")]
    [Arguments("id: Uuid @primary @column(\"/*\");\n    // real\n", "real")]
    [Arguments("id: Uuid @primary;\n    // gone\n\n    # near\n", "near")]
    public async Task The_comment_above_takes_no_code(string above, string? comment)
    {
        var schema = $"module shop\nentity Item {{\n    {above}    label: String\n}}\n";

        await Assert.That(HoverOn(schema, "label:").Comment).IsEqualTo(comment);
    }

    [Test]
    public async Task A_let_that_was_refused_has_no_type()
    {
        var units = """
            module shop
            query broken() {
                from c in Customer
                let wrong = c.nothing
                select c
            }
            """;

        await Assert.That(HoverOn(units, "wrong =").Type).IsNull();
    }

    // The build refuses a name that two other modules declare, and so the hover names no column of either.
    [Test]
    public async Task A_collection_of_an_ambiguous_entity_names_no_column()
    {
        var files = new List<ProjectFile>
        {
            new("/sample/a.goql", "module a\nentity Part { id: Uuid @primary; owner: Box }\n"),
            new("/sample/b.goql", "module b\nentity Part { id: Uuid @primary; owner: Box }\n"),
            new("/sample/c.goql", "module c\nentity Box { id: Uuid @primary; parts: Set<Part> }\n"),
        };

        var names = new NameIndex();
        var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        var name = names.At(
            "/sample/c.goql",
            files[2].Text.IndexOf("parts", StringComparison.Ordinal)
        )!;

        var hover = Hovering.Of(
            project,
            names,
            name,
            x => files.First(f => f.Path == x).Text,
            NamingConvention.SnakeCase
        )!;

        await Assert.That(project.Diagnostics).IsNotEmpty();
        await Assert.That(Told(hover.Places)).IsEqualTo(string.Empty);
    }

    private static string Told(IReadOnlyList<MemberPlace> places) =>
        string.Join(
            ", ",
            places.Select(x => $"{x.Owner} {x.Schema}.{x.Table}.{string.Join('+', x.Columns)}")
        );

    [Test]
    public async Task A_member_of_Bytes_names_its_type_and_column()
    {
        var hover = HoverOn(
            "module shop\n\nentity File {\n    id: Uuid @primary\n    content: Bytes?\n}\n",
            "content:"
        );

        await Assert.That(hover.Declaration).IsEqualTo("content: Bytes?");
        await Assert.That(Told(hover.Places)).IsEqualTo("File shop.file.content");
    }

    [Test]
    public async Task A_json_value_cast_and_its_derived_let_show_optional_type()
    {
        const string source = """
            module shop

            entity Event {
                id: Uuid @primary
                payload: Json
            }

            query read_event() {
                from e in Event
                let city = e.payload["customer"]["city"] as String
                select e {
                    id
                    city
                    total = e.payload["total"] as Decimal
                }
            }
            """;

        var castHover = HoverOn(source, "as String");
        var decimalCastHover = HoverOn(source, "as Decimal");
        var letHover = HoverOn(source, "let city", inside: "city");
        var resultHover = HoverOn(source, "total =", inside: "total");

        await Assert.That(castHover.Kind).IsEqualTo(NameKind.JsonCast);
        await Assert.That(castHover.Type).IsEqualTo("String?");
        await Assert.That(castHover.Comment!).Contains("optional String?");
        await Assert.That(decimalCastHover.Kind).IsEqualTo(NameKind.JsonCast);
        await Assert.That(decimalCastHover.Type).IsEqualTo("Decimal?");
        await Assert.That(letHover.Type).IsEqualTo("String?");
        await Assert.That(resultHover.Kind).IsEqualTo(NameKind.ResultMember);
    }

    [Test]
    public async Task In_zone_and_its_members_show_their_type()
    {
        const string source = """
            module shop

            entity Sale { id: Int @primary; sold_at: DateTime }

            query days(tz: String) {
                from s in Sale
                let local = s.sold_at in zone tz
                let day = local.date
                group s by local.year, today = day into g
                select { g.year; g.today }
            }
            """;

        var zone = HoverOn(source, "zone tz", inside: "zone");

        await Assert.That(zone.Kind).IsEqualTo(NameKind.InZone);
        await Assert.That(zone.Type).IsEqualTo("LocalDateTime");

        await Assert
            .That(HoverOn(source, "let local", inside: "local").Type)
            .IsEqualTo("LocalDateTime");

        await Assert.That(HoverOn(source, "let day", inside: "day").Type).IsEqualTo("Date");
        await Assert.That(HoverOn(source, "g.year", inside: "year").Type).IsEqualTo("Int");
    }

    [Test]
    public async Task A_day_later_is_a_date_and_the_days_between_a_number()
    {
        const string source = """
            module shop

            entity Stay { id: Int @primary; first_day: Date; last_day: Date? }

            query nights_of() {
                from s in Stay
                let next = s.first_day + 1
                let nights = s.last_day - s.first_day
                select { s.id; next; nights }
            }
            """;

        await Assert.That(HoverOn(source, "let next", inside: "next").Type).IsEqualTo("Date");
        await Assert.That(HoverOn(source, "let nights", inside: "nights").Type).IsEqualTo("Int?");
    }

    [Test]
    public async Task An_instant_that_a_duration_moves_is_an_instant()
    {
        const string source = """
            module shop

            entity Lease { id: Int @primary; until: DateTime; shown: LocalDateTime?; some: Int? }

            query ends_of() {
                from l in Lease
                let next = l.until + minutes(5)
                let missing = l.until - seconds(l.some)
                let wall = l.shown + hours(1)
                select { l.id; next; missing; wall }
            }
            """;

        await Assert.That(HoverOn(source, "let next", inside: "next").Type).IsEqualTo("DateTime");

        await Assert
            .That(HoverOn(source, "let missing", inside: "missing").Type)
            .IsEqualTo("DateTime?");

        await Assert
            .That(HoverOn(source, "let wall", inside: "wall").Type)
            .IsEqualTo("LocalDateTime?");
    }

    [Test]
    public async Task A_cast_tells_its_type_and_leads_to_its_scalar()
    {
        const string source = """
            module shop

            scalar Money extending Decimal

            entity Item {
                id: Int @primary
                cost: Decimal
                code: String
            }

            query read_items() {
                from i in Item
                let number = i.code as Int
                select i { id; price = i.cost as Money; number = number }
            }
            """;

        var cast = HoverOn(source, "as Int");

        await Assert.That(cast.Kind).IsEqualTo(NameKind.ValueCast);
        await Assert.That(cast.Comment!).Contains("type Int");
        await Assert.That(HoverOn(source, "let number", inside: "number").Type).IsEqualTo("Int?");
        await Assert
            .That(HoverOn(source, "as Money", inside: "Money").Kind)
            .IsEqualTo(NameKind.Scalar);
    }

    [Test]
    public async Task When_deleted_restrict_and_all_shared_reference_show_their_rule_and_columns()
    {
        const string schema = """
            module shop

            entity Room {
              id: Int @primary
              code: String @unique
            }

            entity Stay {
              id: Int @primary
              room_code: String
              room: Room by (code shared with room_code) @when_deleted(restrict)
              backup_code: String?
              backup: Room? by (code shared with backup_code) @when_deleted(null)
            }
            """;

        var restrictAnnotationHover = HoverOn(schema, "when_deleted(restrict)");
        var roomHover = HoverOn(schema, "room: Room");
        var backupHover = HoverOn(schema, "backup: Room?");

        await Assert
            .That(restrictAnnotationHover.Declaration)
            .IsEqualTo("@when_deleted(delete | null | restrict)");

        await Assert.That(restrictAnnotationHover.Comment).Contains("ON DELETE RESTRICT");
        await Assert.That(Told(roomHover.Places)).IsEqualTo("Stay shop.stay.room_code");
        await Assert.That(roomHover.Places[0].ForeignKeyClause).IsEqualTo("ON DELETE RESTRICT");
        await Assert.That(Told(backupHover.Places)).IsEqualTo("Stay shop.stay.backup_code");
        await Assert.That(backupHover.Places[0].ForeignKeyClause).IsEqualTo("ON DELETE SET NULL");
    }

    [Test]
    public async Task The_name_of_a_foreign_key_says_what_it_names()
    {
        const string schema = """
            module shop

            entity Room {
              id: Int @primary
            }

            entity Stay {
              id: Int @primary
              room: Room @foreign_key(name: "fk_stay_room")
            }
            """;

        var hover = HoverOn(schema, "foreign_key(name");

        await Assert.That(hover.Declaration).IsEqualTo("@foreign_key(name: \"...\")");
        await Assert.That(hover.Comment).Contains("in place of the derived");
    }

    // Feature 094.
    [Test]
    public async Task A_key_of_a_pick_shows_the_member_and_its_count_the_parameter()
    {
        var unit =
            "module shop\nquery q(size: Int) { from c in Customer order by c.id pick size per c.email select c }";

        await Assert
            .That(HoverOn(unit, "pick size per c.email", inside: "email").Declaration!)
            .Contains("email: String");

        await Assert
            .That(HoverOn(unit, "pick size", inside: "size").Declaration!)
            .Contains("size: Int");
    }

    [Test]
    public async Task The_time_of_a_foreign_key_is_told_with_its_delete_rule()
    {
        const string schema = """
            module shop

            entity Room {
              id: Int @primary
            }

            entity Stay {
              id: Int @primary
              room: Room @checked_at(commit)
              former: Room? @when_deleted(null) @checked_at(commit)
            }
            """;

        var annotation = HoverOn(schema, "checked_at(commit)");

        await Assert.That(annotation.Declaration).IsEqualTo("@checked_at(commit)");
        await Assert.That(annotation.Comment).Contains("DEFERRABLE INITIALLY DEFERRED");

        await Assert
            .That(HoverOn(schema, "room: Room").Places[0].ForeignKeyClause)
            .IsEqualTo("DEFERRABLE INITIALLY DEFERRED");

        await Assert
            .That(HoverOn(schema, "former: Room").Places[0].ForeignKeyClause)
            .IsEqualTo("ON DELETE SET NULL DEFERRABLE INITIALLY DEFERRED");
    }

    private static Hover HoverOn(string text, string marker, int skip = 0, string? inside = null) =>
        Ask(text, marker, skip, inside)
        ?? throw new InvalidOperationException($"Nothing at {marker}");

    // The hover at the start of the marker, or of 'inside' after it.
    private static Hover? Ask(string text, string marker, int skip, string? inside)
    {
        var (files, path) = FilesWith(text);
        var names = new NameIndex();
        var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);
        var from = text.IndexOf(marker, StringComparison.Ordinal);
        var at = inside is null ? from : text.IndexOf(inside, from, StringComparison.Ordinal);
        var name = names.At(path, at + skip);

        return name is null
            ? null
            : Hovering.Of(
                project,
                names,
                name,
                x => files.First(f => f.Path == x).Text,
                NamingConvention.SnakeCase
            );
    }

    // The schema, with the text as its units when it is not of the schema, and the file that holds the text.
    private static (List<ProjectFile> Files, string Path) FilesWith(string text)
    {
        var schema = new ProjectFile("/sample/schema.goql", Schema);

        if (Schema.Contains(text, StringComparison.Ordinal))
        {
            return ([schema], schema.Path);
        }

        var units = new ProjectFile("/sample/units.goql", text);

        return ([schema, units], units.Path);
    }
}
