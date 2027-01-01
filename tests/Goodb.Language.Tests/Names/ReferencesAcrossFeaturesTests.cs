using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>References to names that one feature declares and another uses (039).</summary>
public sealed class ReferencesAcrossFeaturesTests
{
    private const string Platform = """
        module platform

        trait Audited {
          note: String?
        }
        """;

    private const string App = """
        module app

        record NewLine {
          code: String
          amount: Int?
        }

        entity Line extending platform.Audited {
          id: Int @primary @generated
          code: String @unique
          amount: Int?

          rules {
            index(note, where: amount == 1)
          }
        }

        entity Other extending platform.Audited {
          id: Int @primary
        }

        entity Ware {
          id: Int @primary
          titles: Map<String, WareTitle>(key: locale)
          codes: Set<String>(from: WareTitle, value: text)
        }

        entity WareTitle {
          id: Int @primary
          ware: Ware
          locale: String
          text: String

          rules {
            unique(ware, locale)
          }
        }
        """;

    private const string Units = """
        module app

        mutation add(rows: List<NewLine>) {
          insert Line l from row in rows matched by l.code { l.code = row.code; l.amount = row.amount }
          else update { l.amount ??= row.amount }
        }

        mutation fill(note: String) {
          update Line l where l.note == note set { l.note ??= note }
        }

        query others() { from o in Other select o { note } }

        query titled(locale: String) {
          from w in Ware
          let title = w.titles[locale]
          where w.titles[locale]?.text == "a"
          order by title?.text
          select { short = title { text }; whole = title; codes = w.codes }
        }

        query lines_page(label: String?, wanted: String? = null, offset: Int? = null) {
          let fallback = label ?? "none"
          let matching = (from l in Line where l.code == wanted when wanted select l)
          select {
            items = (from l in Line where l.code == wanted when wanted order by l.id skip offset when offset take 10 select l { id; code })
            total = count(matching)
            fallback
          }
        }

        query lines_count() {
          select count(from l in Line)
        }
        """;

    [Test]
    public async Task The_fixture_has_no_problem()
    {
        var (project, _) = Check(Units);

        await Assert
            .That(string.Join("\n", project.Diagnostics.Select(x => x.ToString())))
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_member_of_a_trait_of_another_module_has_the_uses_of_every_entity_and_no_parameter()
    {
        await Assert
            .That(Asked("platform.goql", "note"))
            .IsEqualTo(
                """
                app.goql: index([note], where: amount == 1)
                platform.goql: [note]: String?
                units.goql: update Line l where l.[note] == note set { l.note ??= note }
                units.goql: update Line l where l.note == note set { l.[note] ??= note }
                units.goql: query others() { from o in Other select o { [note] } }
                """
            );
    }

    [Test]
    public async Task A_parameter_with_the_name_of_a_member_has_its_own_uses()
    {
        await Assert
            .That(Asked("units.goql", "note: String)"))
            .IsEqualTo(
                """
                units.goql: mutation fill([note]: String) {
                units.goql: update Line l where l.note == [note] set { l.note ??= note }
                units.goql: update Line l where l.note == note set { l.note ??= [note] }
                """
            );
    }

    [Test]
    public async Task A_member_of_a_record_is_not_the_member_of_an_entity_of_its_name()
    {
        await Assert
            .That(Asked("app.goql", "amount: Int?\n}\n\nentity Line"))
            .IsEqualTo(
                """
                app.goql: [amount]: Int?
                units.goql: insert Line l from row in rows matched by l.code { l.code = row.code; l.amount = row.[amount] }
                units.goql: else update { l.amount ??= row.[amount] }
                """
            );
    }

    [Test]
    public async Task The_row_of_a_list_and_the_record_have_their_uses()
    {
        await Assert
            .That(Asked("units.goql", "row in"))
            .IsEqualTo(
                """
                units.goql: insert Line l from [row] in rows matched by l.code { l.code = row.code; l.amount = row.amount }
                units.goql: insert Line l from row in rows matched by l.code { l.code = [row].code; l.amount = row.amount }
                units.goql: insert Line l from row in rows matched by l.code { l.code = row.code; l.amount = [row].amount }
                units.goql: else update { l.amount ??= [row].amount }
                """
            );

        await Assert
            .That(Asked("app.goql", "NewLine"))
            .IsEqualTo(
                """
                app.goql: record [NewLine] {
                units.goql: mutation add(rows: List<[NewLine]>) {
                """
            );
    }

    [Test]
    public async Task What_is_read_of_an_item_of_a_map_is_named()
    {
        await Assert
            .That(Asked("app.goql", "text: String"))
            .IsEqualTo(
                """
                app.goql: codes: Set<String>(from: WareTitle, value: [text])
                app.goql: [text]: String
                units.goql: where w.titles[locale]?.[text] == "a"
                units.goql: order by title?.[text]
                units.goql: select { short = title { [text] }; whole = title; codes = w.codes }
                """
            );
    }

    [Test]
    public async Task An_item_that_a_let_names_is_named_where_it_is_shaped_or_selected_whole()
    {
        await Assert
            .That(Asked("units.goql", "title = w.titles"))
            .IsEqualTo(
                """
                units.goql: let [title] = w.titles[locale]
                units.goql: order by [title]?.text
                units.goql: select { short = [title] { text }; whole = title; codes = w.codes }
                units.goql: select { short = title { text }; whole = [title]; codes = w.codes }
                """
            );
    }

    [Test]
    public async Task A_query_without_from_and_its_results_have_their_references()
    {
        await Assert
            .That(Asked("units.goql", "lines_page("))
            .IsEqualTo(
                "units.goql: query [lines_page](label: String?, wanted: String? = null, offset: Int? = null) {"
            );

        await Assert
            .That(Asked("units.goql", "items = ("))
            .IsEqualTo(
                "units.goql: [items] = (from l in Line where l.code == wanted when wanted order by l.id skip offset when offset take 10 select l { id; code })"
            );

        await Assert
            .That(Asked("units.goql", "fallback = label"))
            .IsEqualTo(
                """
                units.goql: let [fallback] = label ?? "none"
                units.goql: [fallback]
                """
            );

        await Assert
            .That(Asked("units.goql", "offset: Int?"))
            .IsEqualTo(
                """
                units.goql: query lines_page(label: String?, wanted: String? = null, [offset]: Int? = null) {
                units.goql: items = (from l in Line where l.code == wanted when wanted order by l.id skip [offset] when offset take 10 select l { id; code })
                units.goql: items = (from l in Line where l.code == wanted when wanted order by l.id skip offset when [offset] take 10 select l { id; code })
                """
            );

        await Assert
            .That(Asked("units.goql", "lines_count("))
            .IsEqualTo("units.goql: query [lines_count]() {");
    }

    [Test]
    public async Task A_fallback_assignment_whose_alias_matches_the_member_still_names_the_member()
    {
        const string sameAlias = """
            module app

            mutation fill_same_alias(id: Int) {
              update Line note where note.id == id set { note.note ??= "x" }
            }
            """;

        var files = Files(sameAlias);
        var (_, names) = Check(sameAlias);

        var platform = files.Single(x =>
            x.Path.EndsWith("/platform.goql", StringComparison.Ordinal)
        );

        var declared = names.At(
            platform.Path,
            platform.Text.IndexOf("note", StringComparison.Ordinal)
        )!;

        var found = string.Join(
            "\n",
            NameReferences
                .Find(names, files.Select(x => x.Path), declared, withDeclarations: true)
                .Select(x => Line(files, x))
        );

        await Assert
            .That(found)
            .IsEqualTo(
                """
                app.goql: index([note], where: amount == 1)
                platform.goql: [note]: String?
                units.goql: update Line note where note.id == id set { note.[note] ??= "x" }
                """
            );
    }

    [Test]
    public async Task An_atomic_block_has_no_references_and_its_bindings_stay_in_their_scope()
    {
        const string atomicUnits = """
            module app

            mutation add_lines(code: String) {
              with outer = (insert Line l { l.code = code } returning l.id)
              with total = atomic(mode: "checkpoint") {
                with inner = (insert Line l { l.code = code; l.amount = outer } returning l.id)
                update Line l where l.id == inner set { l.amount = outer } returning one l.amount
              }
              update Line l where l.id == outer set { l.amount = total }
            }
            """;

        var files = Files(atomicUnits);
        var (project, names) = Check(atomicUnits);

        await Assert
            .That(string.Join("\n", project.Diagnostics.Select(x => x.ToString())))
            .IsEqualTo(string.Empty);

        var paths = files.Select(x => x.Path).ToList();
        var units = files.Single(x => x.Path.EndsWith("/units.goql", StringComparison.Ordinal));

        string FindAt(string marker)
        {
            var name = names.At(units.Path, units.Text.IndexOf(marker, StringComparison.Ordinal))!;

            return string.Join(
                "\n",
                NameReferences
                    .Find(names, paths, name, withDeclarations: true)
                    .Select(x => Line(files, x))
            );
        }

        // 'atomic' is a keyword that no file declares.
        await Assert.That(FindAt("atomic(mode:")).IsEqualTo(string.Empty);

        await Assert
            .That(FindAt("outer = ("))
            .IsEqualTo(
                """
                units.goql: with [outer] = (insert Line l { l.code = code } returning l.id)
                units.goql: with inner = (insert Line l { l.code = code; l.amount = [outer] } returning l.id)
                units.goql: update Line l where l.id == inner set { l.amount = [outer] } returning one l.amount
                units.goql: update Line l where l.id == [outer] set { l.amount = total }
                """
            );

        await Assert
            .That(FindAt("inner = ("))
            .IsEqualTo(
                """
                units.goql: with [inner] = (insert Line l { l.code = code; l.amount = outer } returning l.id)
                units.goql: update Line l where l.id == [inner] set { l.amount = outer } returning one l.amount
                """
            );

        await Assert
            .That(FindAt("total = atomic"))
            .IsEqualTo(
                """
                units.goql: with [total] = atomic(mode: "checkpoint") {
                units.goql: update Line l where l.id == outer set { l.amount = [total] }
                """
            );

        // An out-of-scope mention of an inner binding after its atomic block does not point back into the block.
        const string leaked = """
            module app

            mutation leaked(code: String) {
              atomic {
                with inner = (insert Line l { l.code = code } returning l.id)
                update Line l where l.id == inner set { l.amount = 1 }
              }
              update Line l where l.id == inner set { l.amount = 2 }
            }
            """;

        var leakedFiles = Files(leaked);
        var (_, leakedNames) = Check(leaked);
        var leakedUnits = leakedFiles.Single(x =>
            x.Path.EndsWith("/units.goql", StringComparison.Ordinal)
        );
        var innerDecl = leakedNames.At(
            leakedUnits.Path,
            leakedUnits.Text.IndexOf("inner = (", StringComparison.Ordinal)
        )!;

        var leakedUses = string.Join(
            "\n",
            NameReferences
                .Find(
                    leakedNames,
                    leakedFiles.Select(x => x.Path),
                    innerDecl,
                    withDeclarations: true
                )
                .Select(x => Line(leakedFiles, x))
        );

        await Assert
            .That(leakedUses)
            .IsEqualTo(
                """
                units.goql: with [inner] = (insert Line l { l.code = code } returning l.id)
                units.goql: update Line l where l.id == [inner] set { l.amount = 1 }
                """
            );
    }

    [Test]
    public async Task A_part_of_a_reference_in_a_key_and_in_on_conflict_names_the_member_of_the_target()
    {
        const string schema = """
            module school

            entity Enrollment {
              tenant_id: Int
              id: Int

              rules {
                primary(tenant_id, id)
              }
            }

            entity Sheet {
              tenant_id: Int
              enrollment: Enrollment by (tenant_id shared, id)
              day: Int
              note: String?

              rules {
                primary(tenant_id, enrollment.id)
                unique(tenant_id, enrollment.id, day)
                index(enrollment.id, day desc)
                check(enrollment.id > 0, name: "numbered")
                index(day, where: enrollment.id > 5)
              }
            }

            mutation record_sheet(tenant_id: Int, enrollment: Enrollment, day: Int, note: String?) {
              insert Sheet s matched by s.tenant_id, s.enrollment.id, s.day { s.tenant_id = tenant_id; s.enrollment = enrollment; s.day = day; s.note = note }
              else update { s.note ??= note }
            }
            """;

        var files = new List<ProjectFile> { new("/sample/school.goql", schema) };
        var names = new NameIndex();
        var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        await Assert
            .That(string.Join("\n", project.Diagnostics.Select(x => x.ToString())))
            .IsEqualTo(string.Empty);

        var idDecl = names.At(
            "/sample/school.goql",
            schema.IndexOf("\n  id: Int", StringComparison.Ordinal) + 3
        )!;

        var idRefs = string.Join(
            "\n",
            NameReferences
                .Find(names, ["/sample/school.goql"], idDecl, withDeclarations: true)
                .Select(x => Line(files, x))
        );

        await Assert
            .That(idRefs)
            .IsEqualTo(
                """
                school.goql: [id]: Int
                school.goql: primary(tenant_id, [id])
                school.goql: enrollment: Enrollment by (tenant_id shared, [id])
                school.goql: primary(tenant_id, enrollment.[id])
                school.goql: unique(tenant_id, enrollment.[id], day)
                school.goql: index(enrollment.[id], day desc)
                school.goql: check(enrollment.[id] > 0, name: "numbered")
                school.goql: index(day, where: enrollment.[id] > 5)
                school.goql: insert Sheet s matched by s.tenant_id, s.enrollment.[id], s.day { s.tenant_id = tenant_id; s.enrollment = enrollment; s.day = day; s.note = note }
                """
            );

        var refDecl = names.At(
            "/sample/school.goql",
            schema.IndexOf("enrollment: Enrollment", StringComparison.Ordinal)
        )!;

        var refRefs = string.Join(
            "\n",
            NameReferences
                .Find(names, ["/sample/school.goql"], refDecl, withDeclarations: true)
                .Select(x => Line(files, x))
        );

        await Assert
            .That(refRefs)
            .IsEqualTo(
                """
                school.goql: [enrollment]: Enrollment by (tenant_id shared, id)
                school.goql: primary(tenant_id, [enrollment].id)
                school.goql: unique(tenant_id, [enrollment].id, day)
                school.goql: index([enrollment].id, day desc)
                school.goql: check([enrollment].id > 0, name: "numbered")
                school.goql: index(day, where: [enrollment].id > 5)
                school.goql: insert Sheet s matched by s.tenant_id, s.[enrollment].id, s.day { s.tenant_id = tenant_id; s.enrollment = enrollment; s.day = day; s.note = note }
                school.goql: insert Sheet s matched by s.tenant_id, s.enrollment.id, s.day { s.tenant_id = tenant_id; s.[enrollment] = enrollment; s.day = day; s.note = note }
                """
            );
    }

    [Test]
    public async Task Statements_of_a_PostgreSQL_alone_project_have_their_references()
    {
        const string pgSchema = """
            module billing

            @table("items")
            entity Item {
              id: Int @primary
              prefix: String
              code: String
              price: Decimal? @check((price ?? 0) * 2 <= 100, name: "doubled")
              active: Bool

              rules {
                check(prefix + "-" + code != "", name: "composed")
                unique(id, where: active && (price ?? 0) >= 0, name: "active_item")
              }
            }

            mutation upsert_item(id: Int, prefix: String, code: String, price: Decimal?) {
              insert Item i matched by i.id where i.active && (i.price ?? 0) >= 0 { i.id = id; i.prefix = prefix; i.code = code; i.price = price; i.active = true }
              else update { i.price ??= price }
            }
            """;

        const string otherModule = """
            module sales

            @table("items")
            entity Item {
              id: Int @primary
            }
            """;

        var files = new List<ProjectFile>
        {
            new("/sample/billing.goql", pgSchema),
            new("/sample/sales.goql", otherModule),
        };
        var settings = RepositoryProjects.Settings with
        {
            Database = Goodb.SourceGeneration.Emit.TargetDatabase.PostgreSql,
        };
        var names = new NameIndex();
        var project = ProjectCheck.Run(files, settings, names);

        await Assert
            .That(string.Join("\n", project.Diagnostics.Select(x => x.ToString())))
            .IsEqualTo(string.Empty);

        var priceDecl = names.At(
            "/sample/billing.goql",
            pgSchema.IndexOf("price: Decimal?", StringComparison.Ordinal)
        )!;

        var priceRefs = string.Join(
            "\n",
            NameReferences
                .Find(names, files.Select(x => x.Path), priceDecl, withDeclarations: true)
                .Select(x => Line(files, x))
        );

        await Assert
            .That(priceRefs)
            .IsEqualTo(
                """
                billing.goql: [price]: Decimal? @check((price ?? 0) * 2 <= 100, name: "doubled")
                billing.goql: price: Decimal? @check(([price] ?? 0) * 2 <= 100, name: "doubled")
                billing.goql: unique(id, where: active && ([price] ?? 0) >= 0, name: "active_item")
                billing.goql: insert Item i matched by i.id where i.active && (i.[price] ?? 0) >= 0 { i.id = id; i.prefix = prefix; i.code = code; i.price = price; i.active = true }
                billing.goql: insert Item i matched by i.id where i.active && (i.price ?? 0) >= 0 { i.id = id; i.prefix = prefix; i.code = code; i.[price] = price; i.active = true }
                billing.goql: else update { i.[price] ??= price }
                """
            );
    }

    // What is typed last is read last, so that what stands before it keeps its lists.
    [Test]
    public async Task A_file_cut_short_at_any_place_still_answers()
    {
        for (var length = 0; length <= Units.Length; length++)
        {
            var typed = Units[..length];
            var (_, names) = Check(typed);
            var paths = Files(typed).Select(x => x.Path).ToList();

            foreach (var name in names.Of("/sample/units.goql"))
            {
                var uses = NameReferences.Find(names, paths, name, withDeclarations: true);

                await Assert.That(name.Declaration is null || uses.Contains(name)).IsTrue();
            }
        }
    }

    private static (CheckedProject Project, NameIndex Names) Check(string units)
    {
        var names = new NameIndex();
        var project = ProjectCheck.Run(Files(units), RepositoryProjects.Settings, names);

        return (project, names);
    }

    private static List<ProjectFile> Files(string units) =>
        [
            new("/sample/app.goql", App),
            new("/sample/platform.goql", Platform),
            new("/sample/units.goql", units),
        ];

    // Each reference to the name at the start of the marker, as its line with the name in brackets.
    private static string Asked(string file, string marker)
    {
        var files = Files(Units);
        var (_, names) = Check(Units);
        var asked = files.Single(x => x.Path.EndsWith("/" + file, StringComparison.Ordinal));
        var name = names.At(asked.Path, asked.Text.IndexOf(marker, StringComparison.Ordinal))!;

        return string.Join(
            "\n",
            NameReferences
                .Find(names, files.Select(x => x.Path), name, withDeclarations: true)
                .Select(x => Line(files, x))
        );
    }

    private static string Line(List<ProjectFile> files, Name name)
    {
        var text = files.Single(x => x.Path == name.Location.FilePath).Text;
        var span = name.Location.TextSpan;
        var start = text.LastIndexOf('\n', span.Start) + 1;
        var end = text.IndexOf('\n', span.End);

        var line = text[start..(end < 0 ? text.Length : end)]
            .Insert(span.End - start, "]")
            .Insert(span.Start - start, "[");

        return $"{Path.GetFileName(name.Location.FilePath)}: {line.Trim()}";
    }
}
