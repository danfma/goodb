using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

public sealed class NameIndexTests
{
    private const string Schema = """
        module app

        alias Title = String

        scalar Code extending String

        entity User {
          id: Uuid @primary
          name: String
          tags: Set<String>
          books: Set<Book>(owner: owner)
        }

        entity Book {
          id: Uuid @primary
          title: Title
          code: Code
          owner: User

          rules {
            unique(owner, title)
          }
        }

        """;

    [Test]
    public async Task A_name_is_what_it_resolves_to_and_not_what_it_looks_like()
    {
        var names = Index(
            """
            query titles(wanted: String) {
              from b in Book
              let next = b.owner.name
              where b.title == wanted && length(b.owner.name) > 0
              select { next; b.title; size = length(trim(b.title)); mine = any(from o in b.owner.books where o.title == wanted); tagged = wanted in b.owner.tags; other = any(from x in Book where x.title == wanted) }
            }
            """
        );

        await Assert
            .That(names)
            .IsEqualTo(
                "titles:Query wanted:Parameter String:ValueType "
                    + "b:RowAlias Book:Entity "
                    + "next:Let b:RowAlias owner:Member name:Member "
                    + "b:RowAlias title:Member wanted:Parameter length:Function b:RowAlias owner:Member name:Member "
                    + "next:Let b:RowAlias title:Member "
                    + "size:ResultMember length:Function trim:Function b:RowAlias title:Member "
                    + "mine:ResultMember any:AggregateFunction o:RowAlias b:RowAlias owner:Member books:Member o:RowAlias title:Member wanted:Parameter "
                    + "tagged:ResultMember wanted:Parameter b:RowAlias owner:Member tags:Member "
                    + "other:ResultMember any:AggregateFunction x:RowAlias Book:Entity x:RowAlias title:Member wanted:Parameter"
            );
    }

    [Test]
    public async Task The_names_of_a_mutation_and_of_its_bindings_are_told_apart()
    {
        var names = Index(
            """
            mutation add(title: Title, who: Uuid, key: Uuid, code: String) {
              with found = (update User u where u.id == who set { u.name = title } returning one u.id)
              insert Book b { b.id = key; b.code = code; b.title = title; b.owner.id = found } returning b
            }
            """
        );

        await Assert
            .That(names)
            .IsEqualTo(
                "add:Mutation title:Parameter Title:Alias who:Parameter Uuid:ValueType key:Parameter Uuid:ValueType "
                    + "code:Parameter String:ValueType "
                    + "found:Binding User:Entity u:RowAlias u:RowAlias id:Member who:Parameter "
                    + "u:RowAlias name:Member title:Parameter u:RowAlias id:Member "
                    + "Book:Entity b:RowAlias b:RowAlias id:Member key:Parameter b:RowAlias code:Member code:Parameter "
                    + "b:RowAlias title:Member title:Parameter b:RowAlias owner:Member id:Member found:Binding b:RowAlias"
            );
    }

    [Test]
    public async Task The_names_of_a_reference_that_is_returned_are_resolved()
    {
        var names = Index(
            """
            mutation drop(key: Uuid) {
              delete Book b where b.id == key returning one { b.owner.id; b.owner }
            }
            """
        );

        await Assert
            .That(names)
            .EndsWith("b:RowAlias owner:Member id:Member b:RowAlias owner:Member");
    }

    // A binding holds no projection, and the editor reads the unit all the same.
    [Test]
    public async Task The_names_of_a_refused_binding_of_a_reference_are_told()
    {
        var names = Index(
            """
            mutation drop(key: Uuid) {
              with gone = (update Book b where b.id == key set { b.code = "a" } returning one { b.owner.id; b.owner })
              delete Book c where c.id == key
            }
            """
        );

        await Assert.That(names).StartsWith("drop:Mutation").And.Contains("gone:Binding");
    }

    [Test]
    public async Task The_names_of_a_query_without_from_are_resolved()
    {
        var names = Index(
            """
            query book_page(owner: Uuid, title: String? = null) {
              let matching = (from b in Book where b.owner.id == owner where b.title == title when title select b)
              select {
                items = (from b in Book where b.owner.id == owner where b.title == title when title order by b.id take 10 select b { id; title })
                total = count(matching)
              }
            }
            """
        );

        await Assert
            .That(names)
            .IsEqualTo(
                "book_page:Query owner:Parameter Uuid:ValueType title:Parameter String:ValueType "
                    + "matching:Let b:RowAlias Book:Entity b:RowAlias owner:Member id:Member owner:Parameter "
                    + "b:RowAlias title:Member title:Parameter title:Parameter b:RowAlias "
                    + "items:ResultMember b:RowAlias Book:Entity b:RowAlias owner:Member id:Member owner:Parameter "
                    + "b:RowAlias title:Member title:Parameter title:Parameter b:RowAlias id:Member b:RowAlias id:Member title:Member "
                    + "total:ResultMember count:AggregateFunction matching:Let"
            );
    }

    [Test]
    public async Task A_file_with_a_syntax_error_gives_the_names_of_what_was_read()
    {
        var names = Index(
            """
            query good() { from b in Book select b }
            query broken(who: Uuid) { from b in Book where b.owner == select b }
            """
        );

        await Assert
            .That(names)
            .IsEqualTo(
                "good:Query b:RowAlias Book:Entity b:RowAlias "
                    + "broken:Query who:Parameter Uuid:ValueType b:RowAlias Book:Entity"
            );
    }

    [Test]
    public async Task The_declarations_of_the_schema_are_named()
    {
        var names = Index(string.Empty, Schema);

        await Assert
            .That(names)
            .IsEqualTo(
                "app:Module Title:Alias String:ValueType Code:Scalar String:ValueType "
                    + "User:Entity id:Member Uuid:ValueType primary:Annotation name:Member String:ValueType "
                    + "tags:Member Set:CollectionType String:ValueType "
                    + "books:Member Set:CollectionType Book:Entity owner:CollectionOption owner:Member "
                    + "Book:Entity id:Member Uuid:ValueType primary:Annotation title:Member Title:Alias "
                    + "code:Member Code:Scalar owner:Member User:Entity "
                    + "rules:Rules unique:Rule owner:Member title:Member"
            );
    }

    [Test]
    public async Task An_index_describes_only_the_requested_files_while_keeping_every_name()
    {
        List<ProjectFile> files =
        [
            new("/sample/schema.goql", Schema),
            new(
                "/sample/units.goql",
                "module app\nquery all() { from b in Book select { b.title } }"
            ),
        ];

        var names = new NameIndex(describes: path => path == "/sample/units.goql");

        ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        await Assert.That(names.Of("/sample/schema.goql")).IsNotEmpty();

        await Assert
            .That(names.Of("/sample/schema.goql").All(x => names.FactOf(x.Location) is null))
            .IsTrue();

        await Assert
            .That(names.Of("/sample/units.goql").Any(x => names.FactOf(x.Location) is not null))
            .IsTrue();
    }

    [Test]
    public async Task An_undeclared_session_value_is_not_kept_in_the_index()
    {
        var names = Index(
            "query check_session() { from b in Book where b.title == session.unknown select b }"
        );

        await Assert.That(names).DoesNotContain("unknown:SessionValue");
    }

    [Test]
    public async Task The_members_of_a_check_are_named_after_the_type_of_any_member()
    {
        var names = Index(
            """
            entity Span {
              id: Uuid @primary
              first: Int
              last: Int @check(last >= first)
              notes: List<String> @check(first > 0)
            }
            """
        );

        await Assert
            .That(names)
            .IsEqualTo(
                "Span:Entity id:Member Uuid:ValueType primary:Annotation first:Member Int:ValueType "
                    + "last:Member Int:ValueType check:Annotation last:Member first:Member "
                    + "notes:Member List:CollectionType String:ValueType check:Annotation first:Member"
            );
    }

    // 063: an index says its members, those it includes and those of its condition, and so does a conflict target.
    [Test]
    public async Task The_members_of_an_index_and_of_a_conflict_condition_are_named()
    {
        var index = Index(
            """
            entity E { id: Int @primary; a: Int; b: Int; rules { index(a desc, where: b > 0); postgres::index(b, include: (a)) } }
            """
        );

        var conflict = Index(
            """
            entity E { id: Int @primary; a: Int; rules { unique(a, where: a > 0) } }
            mutation put(id: Int) { insert E e matched by e.a where e.a > 0 { e.id = id; e.a = 1 } else discard }
            """
        );

        await Assert
            .That(index)
            .Contains(
                "rules:Rules index:Rule a:Member where:ArgumentName b:Member "
                    + "postgres:Database index:Rule b:Member include:ArgumentName a:Member"
            );

        await Assert.That(conflict).Contains("e:RowAlias a:Member e:RowAlias a:Member");
    }

    // 040, 086: part names in `by (…)` are of the target (also through an alias), and what follows `with` is of the owner.
    [Test]
    public async Task The_parts_that_a_reference_shares_are_named()
    {
        var names = Index(
            """
            alias Pupil = Student
            entity Student { id: Int; school: Int; rules { primary(school, id) } }
            entity Enrollment { id: Int @primary; tenant: Int; student: Pupil? by (school shared with tenant, id) }
            """
        );

        await Assert
            .That(names)
            .IsEqualTo(
                "Pupil:Alias Student:Entity "
                    + "Student:Entity id:Member Int:ValueType school:Member Int:ValueType "
                    + "rules:Rules primary:Rule school:Member id:Member "
                    + "Enrollment:Entity id:Member Int:ValueType primary:Annotation tenant:Member Int:ValueType "
                    + "student:Member Pupil:Alias school:Member tenant:Member id:Member"
            );
    }

    [Test]
    public async Task A_function_of_the_database_and_its_calls_are_named()
    {
        var names = Index(
            """
            function folded(value: Title): String? = postgres::"unaccent", sqlite::"lower"
            function joined(parts: List<String>): String = "joined"
            query titles(wanted: String) {
              from b in Book
              where folded(b.title) == app.folded(wanted)
              select b
            }
            query unknown() { from b in Book where other::folded(b.title) == "" select b }
            """
        );

        // What no module declares has no name, nor has the module that is written before it.
        await Assert
            .That(names)
            .IsEqualTo(
                "folded:DatabaseFunction value:Parameter Title:Alias String:ValueType postgres:Database sqlite:Database "
                    + "joined:DatabaseFunction parts:Parameter List:CollectionType String:ValueType String:ValueType "
                    + "titles:Query wanted:Parameter String:ValueType b:RowAlias Book:Entity "
                    + "folded:DatabaseFunction b:RowAlias title:Member "
                    + "app:Module folded:DatabaseFunction wanted:Parameter b:RowAlias "
                    + "unknown:Query b:RowAlias Book:Entity b:RowAlias"
            );
    }

    [Test]
    public async Task A_function_is_no_type_of_a_member_with_its_name()
    {
        var names = Index(
            """
            function folded(value: String): String = "lower"
            entity Odd { id: Uuid @primary; value: folded }
            """
        );

        await Assert.That(names).EndsWith("primary:Annotation value:Member");
    }

    [Test]
    [Arguments(
        "query q() { from b in Book let n = count(from x in User select x.name); let x = b.title; select { n; y = max(from z in Book select x) } }",
        "x:RowAlias@1 x:RowAlias@1 x:Let@3 x:Let@3"
    )]
    [Arguments(
        "query q() { from u in User select { n = count(from x in Book select x.title); m = any(from x in u.books where any(from t in x.owner.books)) } }",
        "x:RowAlias@1 x:RowAlias@1 x:RowAlias@3 x:RowAlias@3"
    )]
    [Arguments(
        "query q() { from u in User select { n = count(from x in Book); m = count(from x in User) } }",
        "x:RowAlias@1 x:RowAlias@2"
    )]
    [Arguments(
        "query q() { from u in User select { longest = max(from b in Book let x = b.owner.name; select x) } }",
        "x:Let@1 x:Let@1"
    )]
    public async Task A_name_used_again_after_its_query_is_what_is_declared_then(
        string units,
        string expected
    )
    {
        List<ProjectFile> files =
        [
            new("/sample/schema.goql", Schema),
            new("/sample/units.goql", "module app\n" + units),
        ];
        var names = new NameIndex();
        var text = files[1].Text;

        var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        var uses = names
            .Of("/sample/units.goql")
            .Where(x =>
                text.Substring(x.Location.TextSpan.Start, x.Location.TextSpan.Length) == "x"
            )
            .ToList();

        await Assert.That(project.Diagnostics).IsEmpty();
        await Assert
            .That(
                string.Join(
                    " ",
                    uses.Select(x =>
                        $"x:{x.Kind}@{uses.FindIndex(u => u.Location == x.Declaration) + 1}"
                    )
                )
            )
            .IsEqualTo(expected);
    }

    [Test]
    public async Task An_alias_whose_name_an_entity_has_names_nothing()
    {
        var names = Index(
            """
            alias Shelf = User
            entity Shelf { id: Uuid @primary }
            query all() { from s in Shelf select { s.id } }
            """
        );

        await Assert.That(names).EndsWith("all:Query s:RowAlias Shelf:Entity s:RowAlias id:Member");
    }

    [Test]
    public async Task A_binding_declared_twice_is_reported_as_it_is_without_an_index()
    {
        List<ProjectFile> files =
        [
            new("/sample/schema.goql", Schema),
            new(
                "/sample/units.goql",
                """
                module app
                mutation add(name: String, id: Uuid) {
                  with a = (insert User u { u.id = id; u.name = name })
                  with a = (insert User v { v.id = id; v.name = name })
                  insert Book b { b.id = id; b.title = name; b.code = name; b.owner = a }
                }
                """
            ),
        ];

        var told = ProjectCheck.Run(files, RepositoryProjects.Settings, new NameIndex());

        await Assert
            .That(string.Join(" ", told.Diagnostics.Select(x => x.Descriptor.Id)))
            .IsEqualTo(
                string.Join(
                    " ",
                    ProjectCheck
                        .Run(files, RepositoryProjects.Settings)
                        .Diagnostics.Select(x => x.Descriptor.Id)
                )
            );
    }

    [Test]
    public async Task A_scalar_is_declared_where_it_is_and_not_at_an_entity_of_its_name()
    {
        List<ProjectFile> files =
        [
            new(
                "/sample/a.goql",
                "module a\nscalar Ticket extending String\nentity X { id: Uuid @primary; c: Ticket }\n"
            ),
            new("/sample/b.goql", "module b\nentity Ticket { id: Uuid @primary }\n"),
        ];
        var names = new NameIndex();

        ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        await Assert
            .That(
                names
                    .Of("/sample/a.goql")
                    .Where(x => x.Kind == NameKind.Scalar)
                    .Select(x => Path.GetFileName(x.Declaration!.FilePath))
                    .Distinct()
            )
            .IsEquivalentTo(["a.goql"]);
    }

    private static string Index(string units, string? schemaOnly = null)
    {
        var files = new List<ProjectFile> { new("/sample/schema.goql", Schema) };

        if (schemaOnly is null)
        {
            files.Add(new("/sample/units.goql", "module app\n" + units));
        }

        var names = new NameIndex();
        ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        var read = files[^1];
        var skipped = schemaOnly is null ? 1 : 0;

        return string.Join(
            " ",
            names
                .Of(read.Path)
                .Skip(skipped)
                .Select(x =>
                    $"{read.Text.Substring(x.Location.TextSpan.Start, x.Location.TextSpan.Length)}:{x.Kind}"
                )
        );
    }
}
