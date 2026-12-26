namespace Goodb.LanguageServer.Tests.Client;

/// <summary>The GoodbQL of the tests, in one place for when the syntax changes.</summary>
internal static class Samples
{
    public const string Schema = """
        module shop;

        entity Customer {
          id: Uuid @primary;
          name: String;
        }

        """;

    public const string Unit = """
        module shop;

        query customer_by_id(id: Uuid) {
          from c in Customer
          where c.id == id
          select { name = c.name }
        }

        """;

    /// <summary>The schema with a type that is none: <c>ORM002</c>.</summary>
    public static string Broken { get; } = Schema.Replace("String", "Strin");
}
