using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The schema of one GoodbQL file: parsed, then validated.</summary>
internal static class SchemaReader
{
    public static SchemaModel Read(string filePath, string text, NamingConvention convention)
    {
        var parse = SchemaParser.Parse(filePath, text);
        var diagnostics = new List<DiagnosticInfo>(parse.Diagnostics);
        diagnostics.AddRange(SchemaValidator.Validate(parse.Entities, convention));

        return new SchemaModel(
            parse.ModuleName,
            filePath,
            new EquatableArray<EntityModel>([.. parse.Entities]),
            new EquatableArray<DiagnosticInfo>([.. diagnostics]),
            parse.ModuleSchema
        );
    }
}
