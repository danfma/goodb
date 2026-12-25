using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The schema of one GoodbQL file: parsed, then held to the rules of one file. A schema that is valid here may still be
/// refused by the rules of the tables (<see cref="ColumnNameRules"/>) and of several files together
/// (<see cref="EntityDeclarations"/>, <see cref="RelationNameRules"/>). A comment that is not closed is reported by the
/// <see cref="UnitParser"/> alone, so a caller has to read the file with it too.
/// </summary>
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
