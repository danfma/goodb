using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests.Replay.Model;

// Where the state of a replay says something other than the model, and where the model has two things on one table,
// column or name. Each side is written as lines, which have to be the same.
internal static class Agreement
{
    public static IReadOnlyList<string> Differences(SchemaByIdentity model, SchemaState state)
    {
        var expected = Lines(model).ToHashSet(StringComparer.Ordinal);
        var actual = Lines(state).ToHashSet(StringComparer.Ordinal);

        return
        [
            .. expected.Except(actual).Select(x => $"the model alone: {x}"),
            .. actual.Except(expected).Select(x => $"the replay alone: {x}"),
            .. Clashes(model),
        ];
    }

    private static IEnumerable<string> Lines(SchemaByIdentity model)
    {
        foreach (var module in model.Modules)
        {
            yield return $"module {module.Name} {module.Schema} {(module.IsKept ? "kept" : "")}";
        }

        foreach (var entity in model.Entities)
        {
            var kind = entity.IsKept ? "kept entity" : "entity";
            var of = entity.QualifiedName;
            yield return $"{kind} {of} in {entity.SchemaName}.{entity.TableName}";

            foreach (var member in entity.Members)
            {
                var target =
                    member.Target is not { } x ? ""
                    : x.IsDropped ? " -> dropped"
                    : $" -> {x.QualifiedName}";

                if (member.IsKept)
                {
                    var uniques = string.Join(
                        ",",
                        member.KeptUniques.Order(StringComparer.Ordinal)
                    );
                    yield return $"kept column {of}.{member.Name} {member.KeptColumn}{target} [{uniques}]";
                }
                else
                {
                    yield return $"{kind} column {of}.{member.Name} {entity.ColumnOf(member)}{target}";
                }
            }

            if (!entity.IsKept)
            {
                foreach (
                    var name in entity
                        .Rules.Where(x => x.Kind is RuleKind.Unique or RuleKind.Primary)
                        .Where(x =>
                            x.Kind == RuleKind.Unique || x.Owner is null || x.Name is not null
                        )
                        .Where(x =>
                            x.Kind == RuleKind.Primary
                            || x.Name is not null
                            || !IsOverTheKey(entity, x)
                        )
                        .Select(entity.NameOf)
                )
                {
                    yield return $"key {of} {name}";
                }
            }
        }
    }

    // A table is given no 'unique' over the columns of its key, which the key already is.
    private static bool IsOverTheKey(EntityObject entity, RuleObject unique) =>
        entity.Rules.Any(x => x.Kind == RuleKind.Primary && x.Over.SequenceEqual(unique.Over));

    private static IEnumerable<string> Lines(SchemaState state)
    {
        var schemas = state
            .Modules.Select(x => (x.ModuleName, Schema: x.ModuleSchema))
            .Concat(state.KeptModules.Select(x => (ModuleName: x.Name, x.Schema)))
            .ToDictionary(x => x.ModuleName, x => x.Schema);

        foreach (var module in state.Modules)
        {
            yield return $"module {module.ModuleName} {module.ModuleSchema} ";
        }

        foreach (var module in state.KeptModules)
        {
            yield return $"module {module.Name} {module.Schema} kept";
        }

        string Table(string module, EntityModel entity)
        {
            var table = EntityTables.Of(
                entity,
                schemas[module] ?? module,
                NamingConvention.SnakeCase
            );

            return $"{table.Schema}.{table.Name}";
        }

        foreach (var module in state.Modules)
        {
            foreach (var entity in module.Entities)
            {
                var of = $"{module.ModuleName}.{entity.Name}";
                yield return $"entity {of} in {Table(module.ModuleName, entity)}";

                foreach (var x in entity.Properties)
                {
                    yield return $"entity column {of}.{x.Name} {x.NameOverride ?? x.Name}";
                }

                foreach (var x in entity.References)
                {
                    var column = x.NameOverride ?? x.Name + "_id";
                    yield return $"entity column {of}.{x.Name} {column} -> {module.ModuleName}.{x.TargetEntity}";
                }
            }
        }

        foreach (var kept in state.Entities)
        {
            var of = $"{kept.Module}.{kept.Entity.Name}";
            yield return $"kept entity {of} in {Table(kept.Module, kept.Entity)}";

            foreach (var x in kept.Entity.Properties)
            {
                yield return $"kept entity column {of}.{x.Name} {x.NameOverride ?? x.Name}";
            }

            foreach (var x in kept.References)
            {
                yield return $"kept entity column {of}.{x.Member} {x.Column} -> {x.Target!.Entity ?? "dropped"}";
            }
        }

        foreach (var x in state.Columns)
        {
            var target = x.Target is { } found ? $" -> {found.Entity ?? "dropped"}" : "";
            var uniques = string.Join(",", x.Uniques.Order(StringComparer.Ordinal));

            yield return $"kept column {x.Module}.{x.Entity}.{x.Member} {x.Column}{target} [{uniques}]";
        }

        // The names that a database is given, as they are lowered.
        var database = DatabaseLowering.Lower(state.Modules, NamingConvention.SnakeCase);

        foreach (var module in state.Modules)
        {
            foreach (var entity in module.Entities)
            {
                var table = Table(module.ModuleName, entity);
                var lowered = database.Tables.Single(x =>
                    $"{x.Table.Schema}.{x.Table.Name}" == table
                );

                foreach (var constraint in lowered.TableConstraints ?? [])
                {
                    if (constraint.Kind is ConstraintIrKind.Unique or ConstraintIrKind.PrimaryKey)
                    {
                        yield return $"key {module.ModuleName}.{entity.Name} {constraint.Name}";
                    }
                }
            }
        }
    }

    private static IEnumerable<string> Clashes(SchemaByIdentity model)
    {
        var tables = model.Entities.SelectMany(x =>
            new[]
            {
                $"postgres {x.SchemaName}.{x.TableName}",
                "sqlite "
                    + SqliteRenderer.TableName(
                        new TableRef(x.SchemaName, x.TableName, x.Table is not null)
                    ),
            }.Select(t => t.ToLowerInvariant())
        );

        var columns = model.Entities.SelectMany(x =>
            x.Members.Select(m => $"{x.QualifiedName} {x.ColumnOf(m)}".ToLowerInvariant())
        );

        // Tables, keys and uniques share the names of their schema. One 'unique' written twice is one.
        var names = model.Entities.SelectMany(x =>
            x.Rules.Where(r =>
                    r.Kind == RuleKind.Unique || (x.IsKept && r.Kind == RuleKind.Primary)
                )
                .Select(r => (Name: x.NameOf(r), Of: string.Join(",", r.Over.Select(x.ColumnOf))))
                .Concat(
                    x.Members.SelectMany(m =>
                        m.KeptUniques.Select(u => (Name: u, Of: x.ColumnOf(m)))
                    )
                )
                .Distinct()
                .Select(n => $"{x.SchemaName} {n.Name}".ToLowerInvariant())
                .Append($"{x.SchemaName} {x.TableName}".ToLowerInvariant())
        );

        return Twice(tables, "two tables")
            .Concat(Twice(columns, "two columns"))
            .Concat(Twice(names, "two names"));
    }

    private static IEnumerable<string> Twice(IEnumerable<string> things, string what) =>
        things.GroupBy(x => x).Where(x => x.Count() > 1).Select(x => $"{what}: {x.Key}");
}
