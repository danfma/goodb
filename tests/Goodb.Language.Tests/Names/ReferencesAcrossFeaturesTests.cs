using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>References to names that one feature declares and another uses (039).</summary>
public sealed class ReferencesAcrossFeaturesTests
{
    private const string Platform = """
        module platform;

        trait Audited {
          note: String?;
        }
        """;

    private const string App = """
        module app;

        record NewLine {
          code: String;
          amount: Int?;
        }

        @index(note, where: amount == 1)
        entity Line extending platform.Audited {
          id: Int @primary @generated;
          code: String @unique;
          amount: Int?;
        }

        entity Other extending platform.Audited {
          id: Int @primary;
        }

        entity Ware {
          id: Int @primary;
          titles: Map<String, WareTitle>(key: locale);
          codes: Set<String>(from: WareTitle, value: text);
        }

        @unique(ware, locale)
        entity WareTitle {
          id: Int @primary;
          ware: Ware;
          locale: String;
          text: String;
        }
        """;

    private const string Units = """
        module app;

        mutation add(rows: List<NewLine>) {
          insert Line l from row in rows { l.code = row.code l.amount = row.amount }
          on conflict (l.code) update { l.amount ??= row.amount }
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
          select { short = title { text }, whole = title, codes = w.codes }
        }

        query lines_page(label: String?, wanted: optional String, offset: optional Int) {
          let fallback = label ?? "none"
          let matching = (from l in Line where l.code == wanted when wanted select l)
          select {
            items = (from l in Line where l.code == wanted when wanted order by l.id skip offset when offset take 10 select l { id, code }),
            total = matching.Count(),
            fallback
          }
        }

        query lines_count() {
          select (from l in Line select l).Count()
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
                app.goql: @index([note], where: amount == 1)
                platform.goql: [note]: String?;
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
            .That(Asked("app.goql", "amount: Int?;\n}\n\n@index"))
            .IsEqualTo(
                """
                app.goql: [amount]: Int?;
                units.goql: insert Line l from row in rows { l.code = row.code l.amount = row.[amount] }
                units.goql: on conflict (l.code) update { l.amount ??= row.[amount] }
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
                units.goql: insert Line l from [row] in rows { l.code = row.code l.amount = row.amount }
                units.goql: insert Line l from row in rows { l.code = [row].code l.amount = row.amount }
                units.goql: insert Line l from row in rows { l.code = row.code l.amount = [row].amount }
                units.goql: on conflict (l.code) update { l.amount ??= [row].amount }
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
            .That(Asked("app.goql", "text: String;"))
            .IsEqualTo(
                """
                app.goql: codes: Set<String>(from: WareTitle, value: [text]);
                app.goql: [text]: String;
                units.goql: where w.titles[locale]?.[text] == "a"
                units.goql: order by title?.[text]
                units.goql: select { short = title { [text] }, whole = title, codes = w.codes }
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
                units.goql: select { short = [title] { text }, whole = title, codes = w.codes }
                units.goql: select { short = title { text }, whole = [title], codes = w.codes }
                """
            );
    }

    [Test]
    public async Task A_query_without_from_and_its_results_have_their_references()
    {
        await Assert
            .That(Asked("units.goql", "lines_page("))
            .IsEqualTo(
                "units.goql: query [lines_page](label: String?, wanted: optional String, offset: optional Int) {"
            );

        await Assert
            .That(Asked("units.goql", "items = ("))
            .IsEqualTo(
                "units.goql: [items] = (from l in Line where l.code == wanted when wanted order by l.id skip offset when offset take 10 select l { id, code }),"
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
            .That(Asked("units.goql", "offset: optional"))
            .IsEqualTo(
                """
                units.goql: query lines_page(label: String?, wanted: optional String, [offset]: optional Int) {
                units.goql: items = (from l in Line where l.code == wanted when wanted order by l.id skip [offset] when offset take 10 select l { id, code }),
                units.goql: items = (from l in Line where l.code == wanted when wanted order by l.id skip offset when [offset] take 10 select l { id, code }),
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
            module app;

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
                app.goql: @index([note], where: amount == 1)
                platform.goql: [note]: String?;
                units.goql: update Line note where note.id == id set { note.[note] ??= "x" }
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
