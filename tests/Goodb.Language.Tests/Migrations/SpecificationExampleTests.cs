using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Language.Tests.Migrations.ParsedMigrations;

namespace Goodb.Language.Tests.Migrations;

// Every migration written in spec 031. A fragment of a block of an entity is put in one; two files shown side by side
// are read apart.
public sealed class SpecificationExampleTests
{
    // The one data statement of the summary is of the second phase, and ORM230.
    [Test]
    public async Task Reads_the_summary_save_its_data_statement()
    {
        var file = Parse(
            """
            # migrations/0002_add_email.goml
            module app;

            alter entity Customer {
              add phone: String?;
              rename mail to email;
              keep notes;          // left the schema; the column and its data stay
              drop fax;            // only ever written by a person
            }

            update Customer c where c.phone is null set { c.phone = "" }

            postgres::sql { UPDATE app.customer SET phone = trim(phone); }   // only on PostgreSQL
            sql { DELETE FROM audit WHERE id < 0; }                          // on every database
            """
        );

        await Assert.That(Places(file)).IsEqualTo("ORM230(11,1)");
        await Assert.That(Kinds(file)).IsEqualTo("ModuleScope,AlterEntity,SqlBlock,SqlBlock");
    }

    [Test]
    [Arguments(
        """
            module app;

            create entity Customer {
              id: Int @primary;
              email: String @column("e_mail") @unique;
              tags: Json?;
            }
            """
    )]
    [Arguments(
        """
            create module sales @schema("public");     # the database schema of the module
            alter module sales @schema("shop");        # moves its tables: ALTER TABLE … SET SCHEMA
            rename module sales to commerce;           # renames the database schema, when it came from the name
            rename entity app.Note to sales.Note;      # an entity that changes module
            alter @table("tb_customer") entity Customer;
            alter entity E { remove @table; }
            alter module m { remove @schema; }
            """
    )]
    [Arguments(
        """
            create entity Invoice {
              id: Long @primary;
              created_at: DateTime;
              total: Decimal @min(0);
            }
            """
    )]
    [Arguments(
        """
            alter entity Customer {
              add phone: String?;                          # a new column
              alter phone: String? @max_length(80);        # restates the whole member
              add referrer: Customer?;                     # a reference is a member too
            }
            """
    )]
    [Arguments(
        """
            alter entity Invoice {
              add @unique(customer, number);
              add @check(issued_at <= due_at, name: "invoice_dates");
              remove @unique(customer, number);
              remove @check(name: "invoice_dates");
              remove constraint "invoice_old_key";     # by database name: for what the model no longer holds
            }
            alter entity Invoice {
              remove @check(name: "invoice_check");
              add @check(issued_at <= due_at, name: "invoice_dates");   # ALTER TABLE … RENAME CONSTRAINT …
            }
            """
    )]
    [Arguments(
        """
            alter entity Order {
              add reviewer: User?;                        # column "reviewer_id" and its foreign key
              alter author: User @column("author_ref");   # renames the column and the foreign key
              keep reviewer;                              # column stays; foreign key and NOT NULL go
              drop reviewer;                              # foreign key and column are removed
              restore notes: String?;       # in an entity
            }
            restore entity Coupon;
            """
    )]
    [Arguments(
        """
            alter entity Customer { rename mail to email; }
            rename entity Customer to Client;
            alter entity Customer {
              rename mail to email;
              alter email: String @column("mail") @unique;   # the column keeps its name: no SQL
            }
            alter entity Customer { drop fax; }
            drop entity Coupon;
            drop module legacy;     # DROP SCHEMA, without CASCADE, after every entity of it was dropped
            """
    )]
    [Arguments(
        """
            alter entity Customer {
              add phone: String = "";                  # existing rows get "", new rows must give a value
              add code: String = todo;                 # `todo`: the file does not build or apply until a person decides
              add active: Bool;                        # no value: valid; `apply` fails if the table has rows
            }
            """
    )]
    [Arguments(
        """
            module app;

            create entity Order {
              id: Long @primary @generated;
              created_at: DateTime @default(std::now());
              status: String @default("open");
              version: Int @concurrency;
            }
            """
    )]
    [Arguments(
        """
            postgres::sql {
              DO $$ BEGIN RAISE NOTICE '}'; END $$;   -- braces and quotes inside a dollar quote do not count
            }
            """
    )]
    [Arguments(
        """
            declare {
              alter entity Customer { alter id: Uuid @primary; }
            } run {
              postgres::sql { … statements written by hand … }
              sqlite::sql   { … }
            }
            """
    )]
    [Arguments(
        """
            without transaction;

            postgres::sql { DROP INDEX CONCURRENTLY IF EXISTS app.customer_email_idx; }
            postgres::sql { CREATE INDEX CONCURRENTLY customer_email_idx ON app.customer (email); }
            """
    )]
    [Arguments(
        """
            create entity Team { id: Int @primary; lead: User?; }
            create entity User { id: Int @primary; team: Team; }
            # CREATE TABLE team; CREATE TABLE user; ADD team_lead_id_fkey; ADD user_team_id_fkey
            """
    )]
    [Arguments(
        """
            # create cannot write this change. Replace `todo` by `sql`, `postgres::sql` or `sqlite::sql` blocks, or leave `run {}`
            # if every database already has it (see `migration mark`).
            declare {
              alter entity Customer { alter id: Uuid @primary; }
              alter entity Order    { alter customer: Customer; }      # depends on the key
            } run {
              todo;
            }
            """
    )]
    [Arguments(
        """
            alter entity Order {
              // The foreign key of "coupon_id" comes back: rows may refer to a Coupon that is gone. Find them with
              // PostgreSQL: SELECT child.* FROM "app"."order" AS child LEFT JOIN "app"."coupon" AS parent ON parent."id" = child."coupon_id" WHERE child."coupon_id" IS NOT NULL AND parent."id" IS NULL;
              // SQLite:     SELECT child.* FROM "app.order" AS child LEFT JOIN "app.coupon" AS parent ON parent."id" = child."coupon_id" WHERE child."coupon_id" IS NOT NULL AND parent."id" IS NULL;
              restore coupon: Coupon?;
            }
            """
    )]
    [Arguments(
        """
            create module shop;

            create entity Customer {
              id: Int @primary;
              mail: String @unique;
              notes: String?;
              fax: String?;
            }
            """
    )]
    [Arguments(
        """
            module shop;

            create entity Order {
              id: Int @primary;
              customer: Customer;
            }

            alter entity Customer {
              // Existing rows need a value, or make it optional: `phone: String?`.
              add phone: String = todo;
              keep notes;          // drop notes;
              keep fax;            // drop fax;
            }
            """
    )]
    [Arguments(
        """
            module shop;

            create entity Note {
              id: Int @primary;
              customer: Customer;
              text: String;
            }

            alter entity Customer {
              // Is `email` the old `mail`? Then replace this block and what follows with:  rename mail to email;
              // One value cannot fill a unique member: fill it, then require it.
              add email: String? @unique;
              keep mail;
            }

            todo;

            alter entity Customer { alter email: String @unique; }
            """
    )]
    [Arguments(
        """
            module shop;

            create entity Note {
              id: Int @primary;
              customer: Customer;
              text: String;
            }

            alter entity Customer {
              rename mail to email;
            }

            postgres::sql {
              INSERT INTO shop.note (id, customer_id, text)
              SELECT id, id, notes FROM shop.customer WHERE notes IS NOT NULL;
            }
            sqlite::sql {
              INSERT INTO "shop.note" (id, customer_id, text)
              SELECT id, id, notes FROM "shop.customer" WHERE notes IS NOT NULL;
            }
            """
    )]
    [Arguments("module shop;\nalter entity Customer { drop notes; }")]
    [Arguments("module shop;\nalter entity Customer { add mobile: String?; }")]
    [Arguments("module shop;\nalter entity Customer { add nickname: String?; }")]
    [Arguments(
        """
            module shop;

            alter entity Order {
              // The foreign key of "coupon_id" goes; the column and its data stay.
              keep coupon;        // drop coupon;
            }

            keep entity Coupon;   // drop entity Coupon;
            """
    )]
    public async Task Reads_each_migration_of_the_text(string text)
    {
        var file = Parse(text);

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(file.Statements.Count).IsGreaterThan(0);
    }
}
