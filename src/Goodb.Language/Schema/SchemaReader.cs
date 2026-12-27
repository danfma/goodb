using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The schema of one GoodbQL file: parsed, then held to the rules of one file. A schema that is valid here may still be
/// refused by the rules of the tables (<see cref="ColumnNameRules"/>) and of several files together
/// (<see cref="EntityDeclarations"/>, <see cref="RelationNameRules"/>).
/// </summary>
internal static class SchemaReader
{
    /// <summary>A file read by itself, with the aliases that it declares.</summary>
    public static SchemaModel Read(string filePath, string text, NamingConvention convention) =>
        ReadAll([(filePath, text)], convention)[0];

    /// <summary>The files of a project, in the order given: an alias of one of them serves its module (035).</summary>
    public static IReadOnlyList<SchemaModel> ReadAll(
        IReadOnlyList<(string Path, string Text)> files,
        NamingConvention convention
    )
    {
        var names = ProjectNames.Resolve(files.Select(x => FileDeclarations.Read(x.Path, x.Text)));

        var read = files.Select(
            (x, i) =>
            {
                var schema = ReadBesideUnits(x.Path, x.Text, convention, names.Files[i]);
                var lexical = LexicalProblems.Of(x.Path, x.Text);

                return schema with
                {
                    Diagnostics = new EquatableArray<DiagnosticInfo>([
                        .. lexical,
                        .. schema.Diagnostics,
                    ]),
                };
            }
        );

        return ModuleFunctions.Shared(read);
    }

    /// <summary>
    /// What is wrong with one file's schema: what reading it found, and for one that reads well what its tables would
    /// find.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> ProblemsOf(
        SchemaModel schema,
        NamingConvention convention
    ) =>
        schema.IsValid
            ? schema
                .Diagnostics.Concat(
                    ColumnNameRules.Problems(
                        schema.Entities,
                        ReferenceTargets.Of(schema.Entities),
                        convention
                    )
                )
                // Said here, as a function of another file of the module is known once every file is read (066).
                .Concat(ModuleFunctions.Problems(schema))
                // Warnings, which are not among those of the model: any of them would leave it unread.
                .Concat(
                    PolicyWarnings.Problems(
                        schema.Entities,
                        ReferenceTargets.Of(schema.Reachable),
                        convention
                    )
                )
            : schema.Diagnostics;

    /// <summary>
    /// The schema for one that reads the units of the file too: what is wrong with its text is then said by the
    /// <see cref="UnitParser"/>, and leaves the entities to be generated.
    /// </summary>
    /// <param name="filePath">The path of the file.</param>
    /// <param name="text">Its text.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <param name="names">What the file takes from its module.</param>
    /// <param name="said">What is told of the names that are read, if anything is.</param>
    /// <param name="cursor">Where a completion is asked for, if one is.</param>
    public static SchemaModel ReadBesideUnits(
        string filePath,
        string text,
        NamingConvention convention,
        FileNames names,
        ParserNames? said = null,
        AskedCursor? cursor = null
    )
    {
        var parse = SchemaParser.Parse(
            filePath,
            text,
            names.Module,
            SchemaValidator.Takes,
            SchemaValidator.TakesOverEntity,
            said,
            cursor
        );

        var diagnostics = new List<DiagnosticInfo>(parse.Diagnostics);
        diagnostics.AddRange(names.Problems);

        // Without the members that a broken alias or a refused trait leaves out, the rules would find only what follows from that.
        if (!parse.LeavesMembersOut)
        {
            diagnostics.AddRange(
                SchemaValidator.Validate(
                    parse.Entities,
                    convention,
                    names.Module.Traits,
                    [.. names.Module.Sessions]
                )
            );
        }

        var namesCollide =
            parse.Suggestions.Count > 0
            && (
                parse.LeavesMembersOut
                || ColumnNameRules
                    .Problems(parse.Entities, ReferenceTargets.Of(parse.Entities), convention)
                    .Any()
            );

        var written = RemovedFormSuggestion.Held(diagnostics, parse.Suggestions, namesCollide);

        return new SchemaModel(
            parse.ModuleName,
            filePath,
            new EquatableArray<EntityModel>([.. parse.Entities]),
            new EquatableArray<DiagnosticInfo>([.. written]),
            parse.ModuleSchema
        )
        {
            Sessions = names.Module.Sessions,
            LeavesMembersOut = parse.LeavesMembersOut,
            Functions = new EquatableArray<DatabaseFunction>([.. parse.Functions]),
            Extensions = new EquatableArray<DatabaseExtension>([.. parse.Extensions]),
            // Only a file that says something of the schema is told that it disagrees, or has a function whose call may
            // name the module. Keeping the place of no other keeps the model of a file of units as it was when a line
            // moves in it.
            ModuleLocation =
                parse.ModuleSchema is not null
                || parse.Entities.Count > 0
                || parse.Functions.Count > 0
                    ? parse.ModuleLocation
                    : null,
        };
    }
}
