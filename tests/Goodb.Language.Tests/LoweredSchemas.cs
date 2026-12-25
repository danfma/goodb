using System;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Language.Tests;

// Schemas read and lowered through the library alone.
internal static class LoweredSchemas
{
    public static SchemaModel Read(string text)
    {
        var schema = SchemaReader.Read("schema/app.goql", text, NamingConvention.SnakeCase);

        return schema.IsValid
            ? schema
            : throw new InvalidOperationException(
                string.Join(" ", schema.Diagnostics.Select(x => x.Message))
            );
    }

    public static DatabaseTables Lower(params string[] texts) =>
        DatabaseLowering.Lower([.. texts.Select(Read)], NamingConvention.SnakeCase);

    public static CreateTableStatement TableOf(string text) => Lower(text).Tables.Single();
}
