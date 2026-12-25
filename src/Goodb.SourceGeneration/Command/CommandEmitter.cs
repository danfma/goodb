using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Emits, per GoodbQL command file, a <c>partial static</c> <c>{Module}Commands</c> class of extension
/// methods on <c>ISession</c> (one per authored command), each carrying build-time SQL on a
/// <c>CompiledCommand&lt;T&gt;</c> (FR-002/FR-005). The SQL is emitted as a per-dialect variant switch keyed
/// by <c>__session.Dialect</c> (005 D3); the parameter binder is dialect-neutral (positional add order).
/// Database names are schema-qualified + convention-resolved. Semantic errors are ORM010/011/012; the
/// offending command is skipped while valid siblings still emit.
/// </summary>
internal static class CommandEmitter
{
    private const string Abs = "global::Goodb.Abstractions";

    public static (string? Source, IReadOnlyList<DiagnosticInfo> Diagnostics) Emit(
        string @namespace,
        CommandFile file,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        var diagnostics = new List<DiagnosticInfo>();
        var units = new List<EmittedUnit>();
        var projections = new List<string>();

        foreach (var command in file.Commands)
        {
            // Its name is reported with the names of the other units; there is no method to write for it.
            if (!GeneratedName.IsIdentifier(Naming.ToPascalCase(command.Name)))
            {
                continue;
            }

            if (entities.Find(command.RootEntity, file.ModuleName) is not { } root)
            {
                diagnostics.Add(
                    entities.Unresolved(command.Name, file.FilePath, command.RootEntity)
                );
                continue;
            }

            if (!Validate(command, root, entities, file.FilePath, diagnostics))
            {
                continue;
            }

            if (UntellableReturning(command, root) is { } untellable)
            {
                diagnostics.Add(untellable);
                continue;
            }

            // Validate each `with` binding's command against its (possibly different) entity (FR-021/FR-022).
            var bindingsOk = true;
            foreach (var binding in command.Bindings)
            {
                if (entities.Find(binding.Command.RootEntity, file.ModuleName) is not { } boundRoot)
                {
                    diagnostics.Add(
                        entities.Unresolved(command.Name, file.FilePath, binding.Command.RootEntity)
                    );
                    bindingsOk = false;
                    continue;
                }

                if (binding.Command.Conflict is { IsIgnore: true } ignore)
                {
                    diagnostics.Add(
                        new DiagnosticInfo(
                            DiagnosticDescriptors.IgnoreInBinding,
                            ignore.Location,
                            new EquatableArray<string>([command.Name, binding.Name])
                        )
                    );
                    bindingsOk = false;
                }

                // The binding's name means nothing outside the mutation, so the diagnostics name the mutation.
                var bound = binding.Command with
                {
                    Name = command.Name,
                };

                if (!Validate(bound, boundRoot, entities, file.FilePath, diagnostics))
                {
                    bindingsOk = false;
                }
            }

            var bindingValues = new WithBindingValidator(
                command.Name,
                file.ModuleName,
                file.FilePath,
                entities,
                diagnostics
            );

            if (!bindingsOk || !bindingValues.Validate(command, root))
            {
                continue;
            }

            var statements = Translate(command, file.ModuleName, entities, convention, diagnostics);

            if (statements is null)
            {
                continue;
            }

            var method = EmitMethod(
                command,
                root,
                file.ModuleName,
                convention,
                entities,
                statements,
                out var projection
            );

            var documentation = FilledDocumentation.Of(
                command,
                x => entities.Find(x.RootEntity, file.ModuleName)!,
                entities.PositionsOf
            );

            var documented = documentation is null ? method : documentation + "\n" + method;

            units.Add(new EmittedUnit(command.Group, documented, Helpers: null));

            if (projection is not null)
            {
                projections.Add(projection);
            }
        }

        if (units.Count == 0)
        {
            return (null, diagnostics);
        }

        var className = Naming.ToPascalCase(file.ModuleName) + "Commands";

        var writer = new SourceWriter()
            .Line("// <auto-generated/>")
            .Line("#nullable enable")
            .Line()
            .Line($"namespace {@namespace};")
            .Line();

        UnitWriter.Write(writer, className, units);

        foreach (var projection in projections)
        {
            writer.Line(projection);
        }

        return (writer.ToString(), diagnostics);
    }

    // What each command of the unit writes and filters by, or null after reporting why the unit cannot be written:
    // a write whose value or filter cannot be honored never runs with another one or with none.
    private static Dictionary<CommandModel, Translated>? Translate(
        CommandModel terminal,
        string module,
        EntityCatalog entities,
        NamingConvention convention,
        List<DiagnosticInfo> diagnostics
    )
    {
        var statements = new Dictionary<CommandModel, Translated>(ReferenceComparer.Instance);
        var bindings = new Dictionary<string, BindingValue?>(System.StringComparer.Ordinal);
        var errorsBefore = ErrorCount(diagnostics);

        foreach (var (name, command) in Steps(terminal))
        {
            var root = entities.Find(command.RootEntity, module)!;

            var scope = new UnitScope(
                new UnitContext(
                    terminal.Name,
                    command.Alias,
                    root,
                    terminal.Parameters,
                    entities,
                    convention
                )
                {
                    Bindings = bindings,
                    ReadsRow = command.Kind != CommandKind.Insert,
                },
                diagnostics
            );

            // An UPDATE numbers its assignments first.
            var translator = new AssignmentTranslator(
                root,
                command.Alias,
                entities,
                convention,
                scope
            );

            var assignments = command
                .Assignments.Select(translator.Translate)
                .OfType<SqlAssignment>()
                .ToList();

            var where = WriteFilter.Translate(command.Filters, scope, terminal.Parameters);

            // Bound after the values of the insert, which the statement writes first.
            var onConflict = TranslateConflictUpdate(command, root, entities, convention, scope);

            var positions =
                command.Kind == CommandKind.Insert
                    ? SchemaFill
                        .OfPositions(command, root, entities, convention, assignments)
                        .ToList()
                    : [];

            var translated = new Translated(assignments, onConflict, where, scope.Binds)
            {
                Positions = positions,
            };

            statements.Add(command, translated);

            if (name is not null)
            {
                bindings[name] = BindingType(command, root);
            }
        }

        return ErrorCount(diagnostics) == errorsBefore ? statements : null;
    }

    // What 'on conflict … update' writes; empty without one.
    private static List<SqlAssignment> TranslateConflictUpdate(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        UnitScope scope
    )
    {
        if (command.Conflict is not { IsIgnore: false } conflict)
        {
            return [];
        }

        // A column alone could be the stored row's or the one the insert proposed.
        scope.QualifiesRoot = true;

        // The insert has no row to read; the update of its conflict reads the stored one.
        scope.ReadsRow = true;

        var translator = new AssignmentTranslator(root, command.Alias, entities, convention, scope);

        return conflict.Assignments.Select(translator.Translate).OfType<SqlAssignment>().ToList();
    }

    private static int ErrorCount(List<DiagnosticInfo> diagnostics) =>
        diagnostics.Count(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

    private static IEnumerable<(string? Name, CommandModel Command)> Steps(CommandModel terminal) =>
        terminal
            .Bindings.Select(x => ((string?)x.Name, x.Command))
            .Concat([((string?)null, terminal)]);

    // The type of the value a 'with' binding holds, or null when it holds a row or a projection.
    private static BindingValue? BindingType(CommandModel command, CatalogEntity root) =>
        BoundValue.Of(command, root) is { } value
            ? new BindingValue(GoodbType.From(value.DslType), value.IsNullable)
            : null;

    private static bool Validate(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        string filePath,
        List<DiagnosticInfo> diagnostics
    )
    {
        var entity = root.Model;
        var columns = new HashSet<string>(
            entity.Properties.Select(p => p.Name),
            System.StringComparer.Ordinal
        );

        var ok = ValidateValues(command, root, entities, filePath, diagnostics);

        if (command.Conflict is { } conflict)
        {
            var problems = new ConflictClauseValidator(
                command,
                conflict,
                root,
                entities.PositionsOf(root)
            ).Problems();

            diagnostics.AddRange(problems);

            // The values of the 'update' block are assigned as those of an 'update' are.
            var update = command with
            {
                Assignments = conflict.Assignments,
            };

            // The values are checked only once the clause is accepted: its problems are reported first.
            ok &=
                problems.Count == 0
                && ValidateValues(update, root, entities, filePath, diagnostics);
        }

        var overruled = new FilledMemberValidator(command, root).Problems();
        diagnostics.AddRange(overruled);
        ok &= overruled.Count == 0;

        var incomplete = AssignmentListValidator.Problems(
            command,
            entity,
            entities.PositionsOf(root),
            filePath
        );

        diagnostics.AddRange(incomplete);

        if (incomplete.Count > 0)
        {
            ok = false;
        }

        if (command.Returning is { } returning)
        {
            foreach (var member in returning.Members.Select(x => x.Name))
            {
                if (!columns.Contains(member))
                {
                    diagnostics.Add(
                        Diag(
                            DiagnosticDescriptors.UnknownQueryColumn,
                            filePath,
                            command.Name,
                            member,
                            entity.Name
                        )
                    );
                    ok = false;
                }
            }
        }

        if (command.Returning is { Kind: ReturningKind.Projection } projected)
        {
            var type = new GeneratedType(
                ResultTypeName(command),
                $"a result member of mutation '{command.Name}'"
            );

            var clashes = GeneratedName
                .Check(
                    type,
                    projected.Members.Select(x => SelectedMembers.Declared(x, "the mutation")),
                    areEntityMembers: true
                )
                .ToList();

            diagnostics.AddRange(clashes);
            ok &= clashes.Count == 0;
        }

        return ok;
    }

    // Each value on its own: the member it goes to, the parameter it comes from and their types.
    private static bool ValidateValues(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        string filePath,
        List<DiagnosticInfo> diagnostics
    )
    {
        var entity = root.Model;
        var ok = true;
        var columns = new HashSet<string>(
            entity.Properties.Select(p => p.Name),
            System.StringComparer.Ordinal
        );
        // FR-020/021: an assignment target may be a value property OR a single reference (`alias.ref = expr`
        // writes the `<ref>_id` FK column).
        var singleRefs = new HashSet<string>(
            entity.References.Where(r => r.Kind == ReferenceKind.Ref).Select(r => r.Name),
            System.StringComparer.Ordinal
        );

        foreach (var assignment in command.Assignments)
        {
            if (!columns.Contains(assignment.Column) && !singleRefs.Contains(assignment.Column))
            {
                diagnostics.Add(
                    Diag(
                        DiagnosticDescriptors.UnknownQueryColumn,
                        filePath,
                        command.Name,
                        assignment.Column,
                        entity.Name
                    )
                );
                ok = false;
            }

            if (
                assignment.Value.Kind == CommandValueKind.Parameter
                && command.Parameters.Any(x => x.Name == assignment.Value.Text && x.IsList)
            )
            {
                diagnostics.Add(
                    Diag(
                        DiagnosticDescriptors.InvalidOperand,
                        filePath,
                        $"'{assignment.Value.Text}' is a list; it is only written after 'in' and 'not in'"
                    ) with
                    {
                        Location = assignment.Value.Location,
                    }
                );

                ok = false;
            }
        }

        // A reference to an entity that does not exist is the schema's ORM002: there is no key to write.
        if (
            command.Assignments.Any(x =>
                singleRefs.Contains(x.Column)
                && AssignedValueValidator.TypeOf(x.Column, root, entities) is null
            )
        )
        {
            ok = false;
        }

        if (!new AssignedValueValidator(command, root, entities, filePath, diagnostics).Validate())
        {
            ok = false;
        }

        return ok;
    }

    // The terminal command alone: the value of a binding is needed, so no row there is a failure and not null.
    private static DiagnosticInfo? UntellableReturning(CommandModel command, CatalogEntity root) =>
        command.Kind != CommandKind.Insert
        && MayReturnNoRow(command)
        && command.Returning?.LoneOptionalMember(root.Model) is { } member
            ? new DiagnosticInfo(
                DiagnosticDescriptors.ReturningCannotTellNoRow,
                member.Location,
                new EquatableArray<string>([command.Name, command.Alias, member.Name])
            )
            : null;

    private static string EmitMethod(
        CommandModel command,
        CatalogEntity root,
        string module,
        NamingConvention convention,
        EntityCatalog entities,
        IReadOnlyDictionary<CommandModel, Translated> statements,
        out string? projection
    )
    {
        // 003 (FR-021/FR-022): a `with`-block mutation runs each binding as its own statement (locals) then
        // the terminal command, all in one transaction.
        if (command.Bindings.Count > 0)
        {
            return EmitWithBlock(command, module, entities, statements, convention, out projection);
        }

        projection = null;

        return command.Kind switch
        {
            CommandKind.Insert => EmitInsert(
                command,
                root,
                convention,
                statements[command],
                out projection
            ),
            CommandKind.Update or CommandKind.Delete => EmitWrite(
                command,
                root,
                convention,
                statements[command],
                out projection
            ),
            _ => throw new System.NotSupportedException($"Unknown command kind: {command.Kind}"),
        };
    }

    // Result shape → (CLR type, materializer expression, optional projection record source). Shared by the
    // with-block emitter and by EmitShapedMethod.
    private static (string Clr, string Materializer, string? Projection) ShapeResult(
        ReturningShape shape,
        CatalogEntity root,
        string projectionName
    )
    {
        var entity = root.Model;

        if (shape.Kind == ReturningKind.Scalar)
        {
            var prop = entity.Properties.First(x => x.Name == shape.Members[0].Name);
            var clr = prop.IsNullable ? prop.ClrType + "?" : prop.ClrType;
            var value = ValueConversion.Read(prop.DslType, $"reader.GetValue<{prop.ClrType}>(0)");
            var read = prop.IsNullable ? $"reader.IsNull(0) ? null : {value}" : value;
            return (clr, $"static reader => {read}", null);
        }

        if (shape.Kind == ReturningKind.Projection)
        {
            var resultType = projectionName;
            var members = shape.Members.Select(x => x.Name).ToArray();
            var fields = members.Select(m =>
            {
                var prop = entity.Properties.First(x => x.Name == m);
                var clr = prop.IsNullable ? prop.ClrType + "?" : prop.ClrType;
                return $"{clr} {Naming.ToPascalCase(m)}";
            });
            var args = members.Select(
                (m, i) =>
                {
                    var prop = entity.Properties.First(x => x.Name == m);

                    var read = ValueConversion.Read(
                        prop.DslType,
                        $"reader.GetValue<{prop.ClrType}>({i})"
                    );

                    return prop.IsNullable ? $"reader.IsNull({i}) ? null : {read}" : read;
                }
            );
            return (
                resultType,
                $"static reader => new {resultType}({string.Join(", ", args)})",
                $"public sealed record {resultType}({string.Join(", ", fields)});"
            );
        }

        return (root.ClrName, $"static reader => new {root.ClrName}(reader)", null);
    }

    // The statement of one command under a result shape (null shape on update/delete ⇒ affected-count, no
    // RETURNING).
    private static SqlStatement BuildStatement(
        CommandModel cmd,
        CatalogEntity root,
        NamingConvention convention,
        ReturningShape? shape,
        Translated translated
    )
    {
        var entity = root.Model;
        var table = EntityTables.Of(entity, root.DefaultSchema, convention);

        if (cmd.Kind == CommandKind.Insert)
        {
            var insertShape =
                shape
                ?? new ReturningShape(ReturningKind.Entity, new EquatableArray<SelectedMember>([]));

            var written = translated
                .Assignments.Concat(SchemaFill.OfInsert(cmd, entity, convention))
                .Concat(translated.Positions)
                .ToList();

            return new InsertStatement(
                table,
                written.Select(x => x.Column).ToList(),
                written.Select(x => x.Value).ToList(),
                ReturningColumns(insertShape, entity, convention),
                Resolution(cmd, entity, convention, translated)
            )
            {
                OverridesGeneratedKey = cmd.Assignments.Any(x =>
                    x.Overwrite is not null
                    && entity.Properties.Any(p => p.Name == x.Column && p.IsGenerated)
                ),
            };
        }

        // A subquery in the condition is correlated with the row through its alias.
        var rowAlias = translated.Where.Any(x => x is ExistsExpr) ? cmd.Alias : null;
        var returning = shape is null ? null : ReturningColumns(shape, entity, convention);

        return cmd.Kind == CommandKind.Update
            ? new UpdateStatement(
                table,
                [
                    .. translated.Assignments,
                    .. SchemaFill.OfUpdate(entity, convention, rowAlias: null),
                ],
                translated.Where,
                returning,
                rowAlias
            )
            : new DeleteStatement(table, translated.Where, returning, rowAlias);
    }

    private static ConflictResolution? Resolution(
        CommandModel command,
        EntityModel entity,
        NamingConvention convention,
        Translated translated
    )
    {
        if (command.Conflict is not { } conflict)
        {
            return null;
        }

        var key = conflict.Key.Select(x => KeyColumn(x, entity, convention)).ToList();

        var update = conflict.IsIgnore
            ? null
            : new ConflictUpdate(
                command.Alias,
                [
                    .. translated.OnConflict,
                    .. SchemaFill.OfUpdate(entity, convention, command.Alias),
                ]
            );

        return new ConflictResolution(key, update);
    }

    private static string KeyColumn(string name, EntityModel entity, NamingConvention convention) =>
        entity.Properties.FirstOrDefault(x => x.Name == name) is { } property
            ? EntityColumns.ValueColumn(property, convention)
            : EntityColumns.ForeignKeyColumn(
                EntityColumns.ToOne(entity).First(x => x.Name == name),
                convention
            );

    // Whether the command may write nothing and so return no row: an insert that ignores a conflict, or an update
    // or a delete whose condition matches none.
    private static bool MayReturnNoRow(CommandModel command) =>
        command.Kind == CommandKind.Insert
            ? command.Conflict is { IsIgnore: true }
            : command.Returning is not null;

    // Emits, inside an already-open method, one command as a uniquely-named PreparedStatement + its execution,
    // to a local (`with` binding or the terminal result). FR-022 sequence step.
    private static void EmitCommandStep(
        SourceWriter w,
        string cancellationToken,
        string suffix,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        string clr,
        string? materializer,
        bool isCount,
        string local,
        bool mayReturnNoRow = false
    )
    {
        var stmtVar = MethodScope.Statement + suffix;
        PreparedStatementWriter.Write(w, stmtVar, statement, binds, UnitWriter.SessionName);

        if (mayReturnNoRow)
        {
            var queryVar = MethodScope.Query + suffix;

            w.Line(
                $"var {queryVar} = new {Abs}.Querying.CompiledQuery<{clr}?>({stmtVar}, {materializer});"
            );

            w.Line($"var {local} = {FirstRow(queryVar, cancellationToken)};");
            return;
        }

        string call;

        if (isCount)
        {
            call =
                $"await {UnitWriter.SessionName}.ExecuteWriteAsync({stmtVar}, {cancellationToken}).ConfigureAwait(false)";
        }
        else
        {
            var cmdVar = MethodScope.Command + suffix;
            w.Line(
                $"var {cmdVar} = new {Abs}.Querying.CompiledCommand<{clr}>({stmtVar}, {materializer});"
            );

            call =
                $"await {UnitWriter.SessionName}.ExecuteCommandAsync({cmdVar}, {cancellationToken}).ConfigureAwait(false)";
        }

        w.Line($"var {local} = {call};");
    }

    // 003 FR-021/FR-022: a `with`-block mutation — each binding runs as its own statement (result → C# local),
    // then the terminal command produces the unit result; all in the active transaction or one of its own, so
    // the unit is all-or-nothing (provider-portable, no CTE). `with`-bound names flow into later commands as locals (e.g. a parent id into a child FK).
    private static string EmitWithBlock(
        CommandModel terminal,
        string module,
        EntityCatalog entities,
        IReadOnlyDictionary<CommandModel, Translated> statements,
        NamingConvention convention,
        out string? projection
    )
    {
        projection = null;
        var methodName = Naming.ToPascalCase(terminal.Name);

        var terminalIsCount = terminal.Kind != CommandKind.Insert && terminal.Returning is null;
        ReturningShape? terminalShape = terminalIsCount
            ? null
            : terminal.Returning
                ?? new ReturningShape(ReturningKind.Entity, new EquatableArray<SelectedMember>([]));

        var terminalEntry = entities.Find(terminal.RootEntity, module)!;
        string terminalClr = "int";
        string? terminalMat = null;
        if (!terminalIsCount)
        {
            var (clr, mat, proj) = ShapeResult(
                terminalShape!,
                terminalEntry,
                ResultTypeName(terminal)
            );

            terminalClr = clr;
            terminalMat = mat;
            projection = proj;
        }

        var optional = MayReturnNoRow(terminal) ? "?" : string.Empty;
        var cancellationToken = CancellationTokenName(terminal);

        var w = OpenMethod(
            terminal,
            $"global::System.Threading.Tasks.ValueTask<{terminalClr}{optional}>"
        );

        EmitDateTimeGuards(w, terminal);

        w.Line(
            $"var {MethodScope.Transaction} = await {UnitWriter.SessionName}.JoinOrBeginTransactionAsync({cancellationToken}).ConfigureAwait(false);"
        );

        // Called as a static method: the extension form needs a using that the consumer may not have.
        w.Line(
            $"await using var {MethodScope.Disposal} = global::System.Threading.Tasks.TaskAsyncEnumerableExtensions.ConfigureAwait({MethodScope.Transaction}, false);"
        );

        foreach (var binding in terminal.Bindings)
        {
            var bcmd = binding.Command;
            var bentry = entities.Find(bcmd.RootEntity, module)!;
            var bIsCount = bcmd.Kind != CommandKind.Insert && bcmd.Returning is null;

            // A binding's default shape is the inserted PK (a scalar) so the local is usable as a FK; an
            // explicit `returning` overrides; update/delete without returning yields the affected count.
            ReturningShape? bshape;
            if (bIsCount)
            {
                bshape = null;
            }
            else if (bcmd.Returning is not null)
            {
                bshape = bcmd.Returning;
            }
            else
            {
                // The check of the bindings refused one without a key.
                var pk = bentry.Key!;

                bshape = new ReturningShape(
                    ReturningKind.Scalar,
                    new EquatableArray<SelectedMember>([new(pk.Name, pk.NameLocation)])
                );
            }

            var bstmt = BuildStatement(bcmd, bentry, convention, bshape, statements[bcmd]);

            string bclr = "int";
            string? bmat = null;
            if (!bIsCount)
            {
                var (clr, mat, _) = ShapeResult(
                    bshape!,
                    bentry,
                    methodName + "_" + binding.Name + "Result"
                );

                bclr = clr;
                bmat = mat;
            }

            EmitCommandStep(
                w,
                cancellationToken,
                "_" + binding.Name,
                bstmt,
                statements[bcmd].Binds,
                bclr,
                bmat,
                bIsCount,
                MethodScope.Identifier(binding.Name)
            );
        }

        var tstmt = BuildStatement(
            terminal,
            terminalEntry,
            convention,
            terminalShape,
            statements[terminal]
        );

        EmitCommandStep(
            w,
            cancellationToken,
            string.Empty,
            tstmt,
            statements[terminal].Binds,
            terminalClr,
            terminalMat,
            terminalIsCount,
            MethodScope.Result,
            MayReturnNoRow(terminal)
        );

        w.Line(
            $"await {MethodScope.Transaction}.CommitAsync({cancellationToken}).ConfigureAwait(false);"
        );
        w.Line($"return {MethodScope.Result};");

        w.Close();
        return w.ToString().TrimEnd('\n');
    }

    private static string EmitInsert(
        CommandModel command,
        CatalogEntity root,
        NamingConvention convention,
        Translated translated,
        out string? projection
    )
    {
        // insert always materializes a result; the default shape is the full entity (`returning alias`).
        var shape =
            command.Returning
            ?? new ReturningShape(ReturningKind.Entity, new EquatableArray<SelectedMember>([]));

        var statement = BuildStatement(command, root, convention, shape, translated);

        return EmitShapedMethod(command, root, shape, statement, translated.Binds, out projection);
    }

    // With an explicit `returning`, an update or delete RETURNs rows shaped like a select (003 FR-017); otherwise
    // it returns the affected-row count (the default + the optimistic-concurrency conflict signal).
    private static string EmitWrite(
        CommandModel command,
        CatalogEntity root,
        NamingConvention convention,
        Translated translated,
        out string? projection
    )
    {
        projection = null;

        var statement = BuildStatement(command, root, convention, command.Returning, translated);

        return command.Returning is { } shape
            ? EmitShapedMethod(command, root, shape, statement, translated.Binds, out projection)
            : EmitWriteMethod(command, statement, translated.Binds);
    }

    // The RETURNING column list (database names) for a result shape: Entity → all columns; Projection → the
    // projected members; Scalar → the single member.
    private static List<string> ReturningColumns(
        ReturningShape shape,
        EntityModel entity,
        NamingConvention convention
    ) =>
        shape.Kind == ReturningKind.Entity
            ? global::Goodb.SourceGeneration.Schema.EntityColumns.SelectColumnNames(
                entity,
                convention
            )
            : shape
                .Members.Select(m =>
                {
                    var prop = entity.Properties.First(x => x.Name == m.Name);
                    return EntityColumns.ValueColumn(prop, convention);
                })
                .ToList();

    // Emits a method whose statement RETURNs rows, materialized per the result shape (entity / projection /
    // scalar) — shared by insert and by update/delete with an explicit `returning` (003 FR-017).
    private static string EmitShapedMethod(
        CommandModel command,
        CatalogEntity root,
        ReturningShape shape,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds,
        out string? projection
    )
    {
        var (clr, materializer, record) = ShapeResult(shape, root, ResultTypeName(command));
        projection = record;

        var mayReturnNoRow = MayReturnNoRow(command);
        var optional = mayReturnNoRow ? "?" : string.Empty;

        var w = OpenMethod(command, $"global::System.Threading.Tasks.ValueTask<{clr}{optional}>");
        EmitStatement(w, statement, binds);

        if (mayReturnNoRow)
        {
            w.Line(
                    $"var {MethodScope.Query} = new {Abs}.Querying.CompiledQuery<{clr}?>({MethodScope.Statement}, {materializer});"
                )
                .Line($"return {FirstRow(MethodScope.Query, CancellationTokenName(command))};")
                .Close();
        }
        else
        {
            w.Line(
                    $"var {MethodScope.Command} = new {Abs}.Querying.CompiledCommand<{clr}>({MethodScope.Statement}, {materializer});"
                )
                .Line(
                    $"return await {UnitWriter.SessionName}.ExecuteCommandAsync({MethodScope.Command}, {CancellationTokenName(command)}).ConfigureAwait(false);"
                )
                .Close();
        }

        return w.ToString().TrimEnd('\n');
    }

    // Null when no row came back.
    private static string FirstRow(string query, string cancellationToken) =>
        $"await {UnitWriter.SessionName}.QuerySingleOrDefaultAsync({query}, {cancellationToken}).ConfigureAwait(false)";

    // A bound date and time of the wrong kind is refused when its statement is bound; in a mutation with bindings
    // the statements before it would already have run, so every one is checked first.
    private static void EmitDateTimeGuards(SourceWriter w, CommandModel terminal)
    {
        var commands = terminal.Bindings.Select(x => x.Command).Append(terminal);

        var bound = new HashSet<string>(
            commands.SelectMany(BoundParameters),
            System.StringComparer.Ordinal
        );

        foreach (var parameter in terminal.Parameters.Where(x => bound.Contains(x.Name)))
        {
            var name = MethodScope.Identifier(parameter.Name);

            if (ValueConversion.Guard(parameter.DslType, name) is not { } guard)
            {
                continue;
            }

            if (!parameter.IsList)
            {
                w.Line($"{guard};");
                continue;
            }

            w.Line($"global::System.ArgumentNullException.ThrowIfNull({name});");
            w.Open($"foreach (var __element in {name})");
            w.Line($"{ValueConversion.Guard(parameter.DslType, "__element")};");
            w.Close();
        }
    }

    // What a command binds from the caller: assigned values, and the parameters of its conditions.
    private static IEnumerable<string> BoundParameters(CommandModel command) =>
        command
            .WrittenValues.Where(x => x.Value.Kind == CommandValueKind.Parameter)
            .Select(x => x.Value.Text)
            .Concat(
                command
                    .Filters.Select(x => x.Condition)
                    .Concat(command.WrittenValues.Select(x => x.Value.Tree).OfType<Expression>())
                    .SelectMany(x => x.DescendantsAndSelf())
                    .OfType<ParameterExpression>()
                    .Select(x => x.Name)
            );

    private static string ResultTypeName(CommandModel command) =>
        GroupName.ResultTypeName(command.Group, Naming.ToPascalCase(command.Name));

    private static string CancellationTokenName(CommandModel command) =>
        MethodScope.CancellationToken(
            command.Parameters.Select(x => x.Name).Concat(command.Bindings.Select(x => x.Name))
        );

    private static SourceWriter OpenMethod(CommandModel command, string returnType)
    {
        // 003: the authored snake_case unit name becomes a PascalCase C# method.
        var methodName = Naming.ToPascalCase(command.Name);

        var declared = string.Join(
            ", ",
            command.Parameters.Select(x => $"{x.ClrType} {MethodScope.Identifier(x.Name)}")
        );

        var parameterList = declared.Length > 0 ? declared + ", " : string.Empty;

        var writer = new SourceWriter().Open(
            $"public async {returnType} {methodName}({parameterList}global::System.Threading.CancellationToken {CancellationTokenName(command)} = default)"
        );

        return writer;
    }

    private static void EmitStatement(
        SourceWriter w,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds
    ) =>
        PreparedStatementWriter.Write(
            w,
            MethodScope.Statement,
            statement,
            binds,
            UnitWriter.SessionName
        );

    // update/delete return the affected-row count (0 on a stale concurrency token → caller's conflict).
    private static string EmitWriteMethod(
        CommandModel command,
        SqlStatement statement,
        IReadOnlyList<SqlBind> binds
    )
    {
        var w = OpenMethod(command, "global::System.Threading.Tasks.ValueTask<int>");
        EmitStatement(w, statement, binds);

        w.Line(
                $"return await {UnitWriter.SessionName}.ExecuteWriteAsync({MethodScope.Statement}, {CancellationTokenName(command)}).ConfigureAwait(false);"
            )
            .Close();

        return w.ToString().TrimEnd('\n');
    }

    private static DiagnosticInfo Diag(
        DiagnosticDescriptor descriptor,
        string filePath,
        params string[] args
    ) =>
        new(
            descriptor,
            new LocationInfo(filePath, default, default),
            new EquatableArray<string>(args)
        );

    /// <summary>What a command writes and filters by, with the values it binds.</summary>
    private sealed record Translated(
        IReadOnlyList<SqlAssignment> Assignments,
        IReadOnlyList<SqlAssignment> OnConflict,
        IReadOnlyList<SqlExpr> Where,
        IReadOnlyList<SqlBind> Binds
    )
    {
        /// <summary>The positions that an insert computes, which its assignments do not give.</summary>
        public IReadOnlyList<SqlAssignment> Positions { get; init; } = [];
    }

    // A unit may bind two identical commands; each keeps its own filter.
    private sealed class ReferenceComparer : IEqualityComparer<CommandModel>
    {
        public static readonly ReferenceComparer Instance = new();

        public bool Equals(CommandModel x, CommandModel y) => ReferenceEquals(x, y);

        public int GetHashCode(CommandModel obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
