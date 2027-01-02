using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.TypeExtensions;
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
        NamingConvention convention,
        TargetDatabase database = TargetDatabase.Every
    )
    {
        var declaring = files
            .Select(x => (File: x, Declarations: FileDeclarations.Read(x.Path, x.Text)))
            .ToList();

        var names = ProjectNames.Resolve(declaring.Select(x => x.Declarations));

        var declared = ProjectDeclarations.Of([
            .. declaring.Select(
                (x, i) =>
                    new DeclaringFile(x.File.Path, x.File.Text, x.Declarations, names.Files[i])
            ),
        ]);

        var linked = SchemaLinker.Link(
            [
                .. declaring.Select(
                    (x, i) =>
                    {
                        var module = declared.NamesOf(names.Files[i]);

                        var schema = ReadBesideUnits(
                            x.File.Path,
                            x.File.Text,
                            convention,
                            database,
                            module,
                            declared.ImportsOf(x.Declarations, module.Module)
                        );

                        return schema with
                        {
                            Unvalidated = schema.Unvalidated! with
                            {
                                Lexical = new EquatableArray<DiagnosticInfo>([
                                    .. LexicalProblems.Of(x.File.Path, x.File.Text),
                                ]),
                            },
                        };
                    }
                ),
            ],
            convention,
            database
        );

        return ModuleFunctions.Shared(linked, convention, database);
    }

    /// <summary>
    /// What is wrong with one file's schema: what reading it found, and for one that reads well what its tables would
    /// find. What several files may have of one place is asked of all of them together, by
    /// <see cref="CheckCaseWarnings"/>.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> ProblemsOf(
        SchemaModel schema,
        NamingConvention convention,
        TargetDatabase database
    ) =>
        schema.IsValid
            ? schema
                .Diagnostics.Concat(
                    ColumnNameRules.Problems(
                        schema.Entities,
                        ReferenceTargets.Of(schema.Reachable),
                        convention,
                        database
                    )
                )
                // Said here, as a function of another file of the module is known once every file is read (066).
                .Concat(ModuleFunctions.Problems(schema, convention, database))
                .Concat(UnholdablePolicies.Problems(schema, database))
                // Warnings, which are not among those of the model: any of them would leave it unread. Those of policies come
                // with the error of a word that silences none (118), also in a view, which has no policy.
                .Concat(
                    PolicyWarnings.Problems(
                        [.. schema.Declared],
                        ReferenceTargets.Of(schema.Reachable),
                        convention,
                        schema.SeenSessions
                    )
                )
                .Concat(
                    KeyColumnWarnings.Problems(
                        schema.Entities,
                        ReferenceTargets.Of(schema.Reachable),
                        convention
                    )
                )
                .Concat(
                    RepeatedUniqueWarnings.Problems(
                        schema.Entities,
                        ReferenceTargets.Of(schema.Reachable),
                        convention,
                        database
                    )
                )
            : schema.Diagnostics;

    /// <summary>
    /// The schema for one that reads the units of the file too: what is wrong with its text is then said by the
    /// <see cref="UnitParser"/>, and leaves the entities to be generated. It is not yet held to the rules, which
    /// <see cref="SchemaLinker"/> does once the other files are read.
    /// </summary>
    /// <param name="filePath">The path of the file.</param>
    /// <param name="text">Its text.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <param name="database">The databases of the project, which decide what is told of the text (095).</param>
    /// <param name="names">What the file takes from its module.</param>
    /// <param name="imports">What the file takes from the declarations of other files.</param>
    /// <param name="said">What is told of the names that are read, if anything is.</param>
    /// <param name="cursor">Where a completion is asked for, if one is.</param>
    public static SchemaModel ReadBesideUnits(
        string filePath,
        string text,
        NamingConvention convention,
        TargetDatabase database,
        FileNames names,
        FileImports imports,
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
            cursor,
            imports
        );

        return new SchemaModel(
            parse.ModuleName,
            filePath,
            new EquatableArray<EntityModel>([.. parse.Entities]),
            new EquatableArray<DiagnosticInfo>([
                .. parse.Diagnostics.Where(x => x.IsToldFor(database)),
                .. names.Problems,
            ]),
            parse.ModuleSchema
        )
        {
            Sessions = names.Module.Sessions,
            SeenSessions = names.Module.SeenSessions,
            Unvalidated = new PendingValidation(
                new EquatableArray<DiagnosticInfo>([]),
                new EquatableArray<string>([.. names.Module.Traits]),
                new EquatableArray<RemovedFormSuggestion>([.. parse.Suggestions])
            ),
            LeavesMembersOut = parse.LeavesMembersOut,
            Records = new EquatableArray<RecordModel>([.. parse.Records]),
            Views = ViewsOf(filePath, text, names, parse),
            Functions = new EquatableArray<DatabaseFunction>([.. parse.Functions]),
            WrittenFunctions = new EquatableArray<WrittenFunction>([.. parse.WrittenFunctions]),
            Extensions = new EquatableArray<DatabaseExtension>([.. parse.Extensions]),
            TypeExtensions = new EquatableArray<TypeExtension>([.. parse.TypeExtensions]),
            Scalars = new EquatableArray<string>([.. parse.Scalars.Select(x => x.Name)]),
            // Only a file that says something of the schema is told that it disagrees, or has a function whose call may
            // name the module. Keeping the place of no other keeps the model of a file of units as it was when a line
            // moves in it.
            ModuleLocation =
                parse.ModuleSchema is not null
                || parse.Entities.Count > 0
                || parse.Functions.Count > 0
                || parse.Views.Count > 0
                || parse.WrittenFunctions.Count > 0
                || parse.TypeExtensions.Count > 0
                    ? parse.ModuleLocation
                    : null,
        };
    }

    // The query of a view is read as those of the units are, which say what is wrong with it (099).
    private static EquatableArray<EntityModel> ViewsOf(
        string filePath,
        string text,
        FileNames names,
        ParseResult parse
    )
    {
        if (parse.Views.Count == 0)
        {
            return new EquatableArray<EntityModel>([]);
        }

        var queries = UnitParser
            .Parse(filePath, text, names.Module)
            .Views.ToDictionary(x => x.NameLocation!);

        return new EquatableArray<EntityModel>([
            .. parse.Views.Select(x =>
                queries.TryGetValue(x.NameLocation!, out var query)
                    ? x with
                    {
                        View = x.View! with { Query = query },
                    }
                    : x
            ),
        ]);
    }
}
