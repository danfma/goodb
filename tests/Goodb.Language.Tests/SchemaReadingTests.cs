using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// A schema read through the library alone: the model, its diagnostics and the DDL of each database.
public sealed class SchemaReadingTests
{
    private const string Shop = """
        module shop;

        entity Customer {
          @primary id: Uuid;
          @unique @max_length(120) email: String;
          nickname: String?;
        }

        @check(total >= 0)
        entity Order {
          @primary id: Uuid;
          total: Decimal;
          buyer: Customer;
        }
        """;

    [Test]
    public async Task Reads_the_model_of_a_schema()
    {
        var schema = Read(Shop);

        await Assert.That(schema.IsValid).IsTrue();
        await Assert.That(schema.ModuleName).IsEqualTo("shop");
        await Assert
            .That(string.Join(",", schema.Entities.Select(x => x.Name)))
            .IsEqualTo("Customer,Order");
        await Assert.That(schema.Entities[1].References[0].TargetEntity).IsEqualTo("Customer");
    }

    [Test]
    public async Task Renders_the_ddl_of_postgresql()
    {
        var ddl = DdlOf(Read(Shop), "PostgreSql");

        await Assert
            .That(ddl)
            .IsEqualTo(
                """
                CREATE SCHEMA IF NOT EXISTS "shop"
                CREATE TABLE IF NOT EXISTS "shop"."customer" ("id" uuid NOT NULL PRIMARY KEY, "email" text NOT NULL, "nickname" text, CONSTRAINT "customer_email_key" UNIQUE ("email"), CONSTRAINT "customer_email_maxlen" CHECK (length("email") <= 120))
                CREATE SCHEMA IF NOT EXISTS "shop"
                CREATE TABLE IF NOT EXISTS "shop"."order" ("id" uuid NOT NULL PRIMARY KEY, "total" numeric NOT NULL, "buyer_id" uuid NOT NULL, CONSTRAINT "order_check" CHECK ("total" >= 0))
                ALTER TABLE "shop"."order" ADD CONSTRAINT "order_buyer_id_fkey" FOREIGN KEY ("buyer_id") REFERENCES "shop"."customer" ("id")
                """
            );
    }

    [Test]
    public async Task Renders_the_ddl_of_sqlite()
    {
        var ddl = DdlOf(Read(Shop), "Sqlite");

        await Assert
            .That(ddl)
            .IsEqualTo(
                """
                CREATE TABLE IF NOT EXISTS "shop.customer" ("id" TEXT NOT NULL PRIMARY KEY, "email" TEXT NOT NULL, "nickname" TEXT, CONSTRAINT "customer_email_key" UNIQUE ("email"), CONSTRAINT "customer_email_maxlen" CHECK (length("email") <= 120))
                CREATE TABLE IF NOT EXISTS "shop.order" ("id" TEXT NOT NULL PRIMARY KEY, "total" TEXT COLLATE goodb_decimal NOT NULL, "buyer_id" TEXT NOT NULL, CONSTRAINT "order_check" CHECK ("total" >= 0), CONSTRAINT "order_buyer_id_fkey" FOREIGN KEY ("buyer_id") REFERENCES "shop.customer" ("id"))
                """
            );
    }

    [Test]
    public async Task Reports_a_diagnostic_with_its_number_text_and_place()
    {
        var schema = Read("module shop;\n\nentity Customer {\n  @primary id: str;\n}\n");
        var diagnostic = schema.Diagnostics[0];

        await Assert.That(schema.IsValid).IsFalse();
        await Assert.That(diagnostic.Descriptor.Id).IsEqualTo("ORM003");
        await Assert.That(diagnostic.Descriptor.DefaultSeverity.ToString()).IsEqualTo("Error");
        await Assert
            .That(diagnostic.Message)
            .IsEqualTo("Property 'id' has unknown GoodbQL type 'str'");
        await Assert.That(diagnostic.Location!.FilePath).IsEqualTo("schema/shop.goql");
        await Assert.That(diagnostic.Location.LineSpan.Start.Line).IsEqualTo(3);
    }

    [Test]
    public async Task Reads_without_roslyn()
    {
        _ = DdlOf(Read(Shop), "PostgreSql");

        var loaded = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetName().Name!);
        var referenced = typeof(SchemaReader)
            .Assembly.GetReferencedAssemblies()
            .Select(x => x.Name!);
        var shipped = Directory
            .GetFiles(AppContext.BaseDirectory, "*.dll")
            .Select(Path.GetFileNameWithoutExtension);

        await Assert.That(loaded.Concat(referenced).Concat(shipped!).Where(IsRoslyn)).IsEmpty();
        await Assert.That(typeof(SchemaReader).Assembly.GetName().Name).IsEqualTo("Goodb.Language");
    }

    private static bool IsRoslyn(string? assembly) =>
        assembly!.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal);

    private static SchemaModel Read(string text) =>
        SchemaReader.Read("schema/shop.goql", text, NamingConvention.SnakeCase);

    private static string DdlOf(SchemaModel schema, string dialect)
    {
        var renderer = DialectRenderers.All.Single(x => x.EnumMember == dialect);
        var schemaName = NamingConventions.Resolve(
            schema.ModuleName,
            null,
            NamingConvention.SnakeCase
        );

        var tables = schema
            .Entities.Where(x => !x.IsAbstract)
            .Select(x =>
                TableLowering.BuildCreateTable(
                    x,
                    schemaName,
                    NamingConvention.SnakeCase,
                    schema.Entities
                )
            )
            .ToList();

        var creations = tables.SelectMany(x =>
            new SqlStatement[] { new CreateSchemaStatement(x.Table.Schema!), x }.Where(s =>
                s is not CreateSchemaStatement || renderer.RendersCreateSchema
            )
        );

        // SQLite declares a foreign key with the table; there is no statement to add it.
        var foreignKeys = tables
            .Where(x => x.ForeignKeys is { Count: > 0 })
            .Select(x => (SqlStatement)new AddForeignKeysStatement(x.Table, x.ForeignKeys!));

        return string.Join(
            "\n",
            creations.Concat(foreignKeys).Select(renderer.Render).Where(x => x.Length > 0)
        );
    }
}
