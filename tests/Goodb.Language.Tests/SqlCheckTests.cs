using System;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

/// <summary><c>@check</c> written in SQL, and <c>@postgres::check</c> (061).</summary>
public sealed class SqlCheckTests
{
    private const string Members = "id: Int @primary; code: String; amount: Int; at: Int;";

    [Test]
    [Arguments("\"amount > 0\"", "amount > 0")]
    [Arguments("\"code != \\\"x\\\"\"", "code != \"x\"")]
    [Arguments("\"amount > 0 &&\n at > 1\"", "amount > 0 && at > 1")]
    [Arguments("\"amount > 0\", language: \"goql\"", "amount > 0")]
    public async Task A_text_without_a_language_is_the_condition_that_it_writes(
        string quoted,
        string unquoted
    )
    {
        var text = Read(Entity($"check({quoted}, name: \"c\");"));
        var plain = Read(Entity($"check({unquoted}, name: \"c\");"));

        await Assert.That(Ids(text)).IsEqualTo(string.Empty);

        await Assert
            .That(Ddl(text, PostgreSqlRenderer.Instance))
            .IsEqualTo(Ddl(plain, PostgreSqlRenderer.Instance));

        await Assert
            .That(Ddl(text, SqliteRenderer.Instance))
            .IsEqualTo(Ddl(plain, SqliteRenderer.Instance));
    }

    [Test]
    [Arguments("check(\"amont > 0\");", "amont")]
    [Arguments("check(\"code != \\\"x\\\" && amont > 0\");", "amont")]
    [Arguments("check(\"amount > 0 &&\n    amont > 0\");", "amont")]
    public async Task An_error_inside_a_text_stands_at_its_place_in_the_file(
        string annotation,
        string at
    )
    {
        var source = Entity(annotation);

        var problem = Read(source).Diagnostics.Single();

        await Assert.That(problem.Descriptor.Id).IsEqualTo("ORM031");
        await Assert.That(TextAt(source, problem)).IsEqualTo(at);

        var line = problem.Location!.LineSpan.Start;

        await Assert
            .That(source.Split('\n')[line.Line].Substring(line.Character, at.Length))
            .IsEqualTo(at);
    }

    [Test]
    [Arguments("length(code) = 11")]
    [Arguments("length(code) == 11")]
    [Arguments("code ~ '^[0-9]+$'")]
    [Arguments("code LIKE 'a%'")]
    [Arguments("amount = 1")]
    [Arguments("lower(code) != code")]
    [Arguments("public::f(code)")]
    [Arguments("")]
    public async Task SQL_that_was_meant_is_told_to_say_so(string sql)
    {
        var schema = Read(Entity($"check(\"{sql}\", name: \"c\");"));

        await Assert.That(schema.Diagnostics).IsNotEmpty();
        await Assert.That(schema.Diagnostics[0].Message).Contains("language: \"sql\"");
    }

    [Test]
    [Arguments("check(\"length(code) == 11\", language: \"goql\", name: \"c\");")]
    [Arguments("check(length(code) == 11, name: \"c\");")]
    public async Task What_is_said_to_be_GoodbQL_is_not_told_of_SQL(string annotation)
    {
        var schema = Read(Entity(annotation));

        await Assert.That(schema.Diagnostics).IsNotEmpty();
        await Assert.That(schema.Diagnostics[0].Message).DoesNotContain("language:");
    }

    [Test]
    [Arguments("check(\"a\", language: \"tsql\", name: \"c\");", "ORM500")]
    [Arguments("check(amount > 0, language: \"SQL\", name: \"c\");", "ORM500")]
    [Arguments("check(\"amount > 0\", language: sql, name: \"c\");", "ORM500")]
    [Arguments("check(amount > 0, language: \"sql\", name: \"c\");", "ORM501")]
    [Arguments("check(length(code) = 11, language: \"sql\", name: \"c\");", "ORM501")]
    [Arguments("check(\"a\" == code, language: \"sql\", name: \"c\");", "ORM501")]
    [Arguments("check(\"amount > 0\", language: \"sql\");", "ORM502")]
    public async Task The_arguments_of_a_check_are_judged(string annotation, string id)
    {
        var schema = Read(Entity(annotation));

        await Assert.That(Ids(schema)).IsEqualTo(id);
        await Assert
            .That(schema.Entities.Single(x => x.Name == "E").Constraints.Count)
            .IsEqualTo(0);
    }

    [Test]
    public async Task Sql_without_quotes_shows_the_rule_form_in_rules_and_the_annotation_form_on_a_member()
    {
        var inRules = Read(Entity("check(amount > 0, language: \"sql\", name: \"c\");"))
            .Diagnostics.Single();

        var onMember = Read(
            """
            module d;
            entity E {
              id: Int @primary;
              amount: Int @check(amount > 0, language: "sql", name: "c");
            }
            """
        )
            .Diagnostics.Single();

        await Assert.That(inRules.Descriptor.Id).IsEqualTo("ORM501");

        await Assert
            .That(inRules.Message)
            .Contains(
                "as in check(\"length(code) = 11\", language: \"sql\", name: \"code_length\")"
            )
            .And.DoesNotContain("@check");

        await Assert.That(onMember.Descriptor.Id).IsEqualTo("ORM501");

        await Assert
            .That(onMember.Message)
            .Contains("@check(\"length(code) = 11\", language: \"sql\", name: \"code_length\")");
    }

    [Test]
    public async Task Sql_without_quotes_after_an_at_in_rules_shows_the_form_without_it()
    {
        var problems = Read(
            Entity("@check(amount > 0, language: \"sql\", name: \"c\");")
        ).Diagnostics;

        await Assert
            .That(problems.Single(x => x.Descriptor.Id == "ORM501").Message)
            .EndsWith(
                "as in check(\"length(code) = 11\", language: \"sql\", name: \"code_length\")"
            );
    }

    [Test]
    public async Task Another_language_is_told_both()
    {
        var problem = Read(Entity("check(\"a\", language: \"tsql\", name: \"c\");"))
            .Diagnostics.Single();

        await Assert.That(problem.Message).Contains("\"goql\"");
        await Assert.That(problem.Message).Contains("\"sql\"");
    }

    [Test]
    [Arguments("length(code) = 11")]
    [Arguments("code <> ')' AND code <> '(' AND code <> ';' AND code <> '--' AND code <> '/*'")]
    [Arguments("code <> 'it''s)'")]
    [Arguments("\"a)b;\"\" --\" > 0")]
    [Arguments("(amount > 0) AND (at - -1 > 0)")]
    [Arguments("amount / 2 > at * 3 - 1")]
    public async Task SQL_that_stays_in_its_parentheses_is_taken(string sql)
    {
        await Assert.That(Ids(Read(Entity(SqlCheck(string.Empty, sql))))).IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments("postgres", "code ~ $$a)b;$$")]
    [Arguments("postgres", "code ~ $x$ $$ ) $x$")]
    [Arguments("postgres", "code <> E'\\')'")]
    [Arguments("postgres", "a$b$ > 0")]
    [Arguments("sqlite", "[a)b] > 0 AND `c;d` > 0")]
    [Arguments("sqlite", "code <> 'a\\'")]
    [Arguments("postgres", "code <> E'a'\n'\\')'")]
    [Arguments("postgres", "amount > 1$$)$$")]
    public async Task Each_database_is_read_by_its_own_quotes(string database, string sql)
    {
        var annotation = SqlCheck(database + "::", sql);

        await Assert.That(Ids(Read(Entity(annotation)))).IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments("", "")]
    [Arguments("", "   ")]
    [Arguments("", "amount > 0) OR (1 = 1")]
    [Arguments("", "(amount > 0")]
    [Arguments("", "amount > 0); DROP TABLE t; --")]
    [Arguments("", "amount > 0;")]
    [Arguments("", "amount > 0 -- )")]
    [Arguments("", "amount > 0 /* ) */")]
    [Arguments("", "code <> 'a")]
    [Arguments("", "\"code <> 1")]
    [Arguments("", "code <> $$)$$")]
    [Arguments("postgres::", "code <> $x$ a $y$")]
    [Arguments("postgres::", "code <> E'\\'")]
    [Arguments("postgres::", "[a)b] > 0")]
    [Arguments("sqlite::", "[a > 0")]
    [Arguments("sqlite::", "code <> $$)$$")]
    [Arguments("postgres::", "code <> E'a'\n'\\'")]
    public async Task SQL_that_would_leave_its_parentheses_is_refused(string prefix, string sql)
    {
        await Assert.That(Ids(Read(Entity(SqlCheck(prefix, sql))))).IsEqualTo("ORM503");
    }

    [Test]
    [Arguments("@check(\"value > 0\", language: \"sql\", name: \"c\")")]
    [Arguments("@postgres::check(\"value > 0\", language: \"sql\", name: \"c\")")]
    public async Task SQL_does_not_stand_on_a_scalar(string annotation)
    {
        var schema = Read(
            $"module d; scalar S extending Int {annotation}; entity E {{ id: Int @primary; s: S; }}"
        );

        await Assert.That(Ids(schema)).IsEqualTo("ORM504");
        await Assert.That(schema.Diagnostics.Single().Message).Contains("'S'");
    }

    [Test]
    public async Task A_check_of_one_database_is_in_that_one_alone()
    {
        var schema = Read(
            Entity(
                "check(amount > 0, name: \"both\");\n"
                    + "check(\"length(code) = 11\", language: \"sql\", name: \"sql_both\");\n"
                    + "postgres::check(amount > 1, name: \"pg\");\n"
                    + "sqlite::check(\"code GLOB '9*'\", language: \"sql\", name: \"lite\");"
            )
        );

        await Assert.That(Ids(schema)).IsEqualTo(string.Empty);

        var postgres = Ddl(schema, PostgreSqlRenderer.Instance);
        var sqlite = Ddl(schema, SqliteRenderer.Instance);

        await Assert.That(postgres).Contains("CONSTRAINT \"sql_both\" CHECK (length(code) = 11)");
        await Assert.That(sqlite).Contains("CONSTRAINT \"sql_both\" CHECK (length(code) = 11)");
        await Assert.That(postgres).Contains("\"both\"");
        await Assert.That(sqlite).Contains("\"both\"");
        await Assert.That(postgres).Contains("\"pg\"");
        await Assert.That(postgres).DoesNotContain("\"lite\"");
        await Assert.That(sqlite).Contains("CONSTRAINT \"lite\" CHECK (code GLOB '9*')");
        await Assert.That(sqlite).DoesNotContain("\"pg\"");
    }

    [Test]
    [Arguments(
        "abstract entity B { code: String; @BASE } entity E extending B { id: Int @primary }"
    )]
    [Arguments("trait B { code: String; @BASE } entity E extending B { id: Int @primary }")]
    public async Task SQL_of_a_base_is_inherited(string module)
    {
        const string check = "rules { check(\"code <> ''\", language: \"sql\", name: \"c\"); }";

        var declared = module.Replace("@BASE", check);

        var schema = Read("module d; " + declared);

        await Assert.That(Ids(schema)).IsEqualTo(string.Empty);
        await Assert.That(Ddl(schema, PostgreSqlRenderer.Instance)).Contains("CHECK (code <> '')");
    }

    [Test]
    [Arguments("postgres", "sqlite", "")]
    [Arguments("sqlite", "postgres", "")]
    [Arguments("postgres", "postgres", "ORM032")]
    [Arguments("sqlite", "sqlite", "ORM032")]
    [Arguments("", "postgres", "ORM032")]
    [Arguments("postgres", "", "ORM032")]
    [Arguments("", "sqlite", "ORM032")]
    [Arguments("", "", "ORM032")]
    public async Task A_name_is_written_once_for_each_database(string one, string other, string ids)
    {
        var schema = Read(Entity(Named(one) + "\n" + Named(other)));

        await Assert.That(Clashes(schema)).IsEqualTo(ids);
    }

    [Test]
    public async Task A_third_check_of_a_name_is_judged_against_both_before_it()
    {
        var schema = Read(
            Entity(string.Join('\n', Named("postgres"), Named("sqlite"), Named("sqlite")))
        );

        await Assert.That(Clashes(schema)).IsEqualTo("ORM032");
    }

    [Test]
    [Arguments("length(code) = 3", true)]
    [Arguments("length(\"Code\") = 3", true)]
    [Arguments("CODE <> ''", true)]
    [Arguments("t.code <> ''", true)]
    [Arguments("codes <> 1 AND my_code <> 1", false)]
    [Arguments("note <> 'code' AND note <> $$code$$", false)]
    public async Task SQL_may_name_a_column_outside_its_texts(string sql, bool named)
    {
        var read = CheckSql.TryFrom(sql, DatabaseName.PostgreSql, out _)!.Value;

        await Assert.That(read.MayName("code")).IsEqualTo(named);
    }

    // What starts a line after an E'…' is a name, and the text after it has no escapes: a no-break space is a character
    // of a name, and not a blank.
    [Test]
    public async Task A_text_continues_an_escape_string_only_after_blanks_of_the_database()
    {
        const string Leaves = "name <> E'a'\n\u00a0'\\') OR (true) OR ('";

        var read = CheckSql.TryFrom(Leaves, DatabaseName.PostgreSql, out var problem);

        await Assert.That(read).IsNull();
        await Assert.That(problem).IsEqualTo("a ')' closes no '(' of its own");
    }

    // '$a(()' is one variable of SQLite, which leaves the ')' after it without a '('.
    [Test]
    public async Task A_variable_of_SQLite_is_read_as_one_piece()
    {
        var read = CheckSql.TryFrom("$a(()) IS NULL", DatabaseName.Sqlite, out var problem);

        await Assert.That(read).IsNull();
        await Assert.That(problem).IsEqualTo("a ')' closes no '(' of its own");
    }

    // The annotations of another feature give a member another type in C# (045) or in the database (044), and neither
    // is anything that a check says.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_type_of_the_user_and_a_column_type_leave_the_checks_as_they_are(
        string database
    )
    {
        const string Plain = """
            module d
            scalar Mail extending String @postgres::check(mail != "x", name: "mail_scalar")
            entity E {
              id: Int @primary
              mail: Mail @check("length(mail) > 5", language: "sql", name: "mail_length") @check(mail != "y")
              code: String @check("length(code) = 3", language: "sql", name: "code_length")
              data: Bytes @check("length(data) = 4", language: "sql", name: "data_length") @length(4, 4)
            }
            """;

        var typed = Plain
            .Replace("@postgres::check(mail", "@csharp(\"Domain.Email\") @postgres::check(mail")
            .Replace("code: String", "code: String @postgres::column_type(\"varchar(8)\")");

        var renderer = RendererFor(database);

        var schema = Read(typed);

        await Assert.That(Ids(schema)).IsEqualTo(string.Empty);

        await Assert
            .That(Constraints(Ddl(schema, renderer)))
            .IsEqualTo(Constraints(Ddl(Read(Plain), renderer)));

        await Assert.That(Ddl(schema, renderer)).DoesNotContain("Domain");
    }

    [Test]
    public async Task SQL_on_a_scalar_with_a_type_of_the_user_is_refused_as_on_any_other()
    {
        var schema = Read(
            "module d; scalar Mail extending String @csharp(\"Domain.Email\") "
                + "@check(\"value <> ''\", language: \"sql\", name: \"c\"); entity E { id: Int @primary; m: Mail }"
        );

        await Assert.That(Ids(schema)).IsEqualTo("ORM504");
    }

    private static ISqlDialectRenderer RendererFor(string database) =>
        database == "postgres" ? PostgreSqlRenderer.Instance : SqliteRenderer.Instance;

    // What a table is held to, without its columns.
    private static string Constraints(string ddl) =>
        ddl[ddl.IndexOf("CONSTRAINT", StringComparison.Ordinal)..];

    private static string Named(string database) =>
        $"{(database.Length == 0 ? "" : database + "::")}check(amount > 0, name: \"c\");";

    private static string SqlCheck(string prefix, string sql) =>
        $"{prefix}check(\"{sql.Replace("\"", "\\\"")}\", language: \"sql\", name: \"c\");";

    private static string Entity(string rules) =>
        $"module d\nabstract entity Base {{ code: String; amount: Int; at: Int }}\nentity E extending Base {{\n  id: Int @primary\n  rules {{\n{rules}\n  }}\n}}";

    private static SchemaModel Read(string text) =>
        SchemaReader.Read("schema/app.goql", text, NamingConvention.SnakeCase);

    private static string Ids(SchemaModel schema) =>
        string.Concat(schema.Diagnostics.Select(x => x.Descriptor.Id));

    // Names are judged over every file of a project.
    private static string Clashes(SchemaModel schema) =>
        string.Concat(
            RelationNameRules
                .Problems(
                    [schema],
                    NamingConvention.SnakeCase,
                    TargetDatabase.Every,
                    runsOnPostgreSql: true
                )
                .Select(x => x.Descriptor.Id)
        );

    private static string TextAt(string source, DiagnosticInfo problem) =>
        source.Substring(problem.Location!.TextSpan.Start, problem.Location.TextSpan.Length);

    private static string Ddl(SchemaModel schema, ISqlDialectRenderer renderer) =>
        string.Join(
            ';',
            DatabaseLowering
                .Lower([schema], NamingConvention.SnakeCase)
                .Tables.Select(renderer.Render)
        );
}
