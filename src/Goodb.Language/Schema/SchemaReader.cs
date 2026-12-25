using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The schema of one GoodbQL file: parsed, then held to the rules of one file. A schema that is valid here may still be
/// refused by the rules of the tables (<see cref="ColumnNameRules"/>) and of several files together
/// (<see cref="EntityDeclarations"/>, <see cref="RelationNameRules"/>).
/// </summary>
internal static class SchemaReader
{
    public static SchemaModel Read(string filePath, string text, NamingConvention convention)
    {
        var schema = ReadBesideUnits(filePath, text, convention);
        var lexical = LexicalProblems.Of(filePath, text);

        return schema with
        {
            Diagnostics = new EquatableArray<DiagnosticInfo>([.. lexical, .. schema.Diagnostics]),
        };
    }

    /// <summary>
    /// The schema for one that reads the units of the file too: what is wrong with its text is then said by the
    /// <see cref="UnitParser"/>, and leaves the entities to be generated.
    /// </summary>
    public static SchemaModel ReadBesideUnits(
        string filePath,
        string text,
        NamingConvention convention
    )
    {
        var parse = SchemaParser.Parse(
            filePath,
            text,
            SchemaValidator.Takes,
            SchemaValidator.TakesOverEntity
        );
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
