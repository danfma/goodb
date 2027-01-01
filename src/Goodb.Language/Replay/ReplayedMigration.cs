using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// One migration while it is replayed: the module of its names, what it is refused for (ORM236), and what waits
/// for its end, or for a later statement, to be judged.
/// </summary>
internal sealed class ReplayedMigration
{
    private readonly List<DiagnosticInfo> _diagnostics = [];
    private readonly HashSet<ReplayedEntity> _withFormerRules = [];

    public ReplayedMigration(ReplayedDatabase database, string path)
    {
        Database = database;
        Path = path;
        ReferenceFills = [];
        LaterKeys = [];
        LeftMembers = [];

        Label =
            MigrationFileName.From(path)?.Label ?? System.IO.Path.GetFileNameWithoutExtension(path);
    }

    public ReplayedDatabase Database { get; }

    public string Path { get; }

    /// <summary>What it is called, as in <c>0002_add_email</c>.</summary>
    public string Label { get; }

    /// <summary>The module of the last <c>module x;</c> or <c>create module x;</c>.</summary>
    public string? Scope { get; set; }

    /// <summary>Whether the statement is one of a <c>declare</c>, which changes keys and nothing runs.</summary>
    public bool IsDeclared { get; set; }

    public IReadOnlyList<DiagnosticInfo> Diagnostics => _diagnostics;

    /// <summary>
    /// Whether an error was reported. A warning refuses nothing: the replay goes on, or what comes after it would have no
    /// SQL and still be recorded as applied.
    /// </summary>
    public bool IsRefused => _diagnostics.Any(x => x.IsError);

    /// <summary>The values for existing rows of the references, whose type is that of the key at the end.</summary>
    public Dictionary<(ReplayedEntity Owner, string Member), MemberDefault> ReferenceFills { get; }

    /// <summary>
    /// The members of one column written as references to an entity that a later statement creates: its key says, once
    /// it is there, whether other columns hold them.
    /// </summary>
    public Dictionary<(ReplayedEntity Owner, string Member), LaterKey> LaterKeys { get; }

    /// <summary>
    /// Where a member was last dropped or kept by this migration, which a reference that shared it may still name when
    /// the entity is kept.
    /// </summary>
    public Dictionary<(ReplayedEntity Owner, string Member), LocationInfo> LeftMembers { get; }

    /// <summary>The rules of the entity as they were written before this migration made a relation a value.</summary>
    public FormerRules FormerRulesOf(ReplayedEntity entity)
    {
        // Those of a migration before this one ended with it.
        if (_withFormerRules.Add(entity))
        {
            entity.FormerRules = new FormerRules();
        }

        return entity.FormerRules;
    }

    /// <summary>Leaves nothing of a member for the end: it is written anew, or it is gone.</summary>
    public void Forget(ReplayedEntity owner, string member)
    {
        ReferenceFills.Remove((owner, member));
        LaterKeys.Remove((owner, member));
    }

    public void Refuse(LocationInfo location, string problem) =>
        Report(
            new DiagnosticInfo(
                DiagnosticDescriptors.StatementDoesNotFit,
                location,
                new EquatableArray<string>([problem])
            )
        );

    /// <summary>
    /// Judges the members of <see cref="LaterKeys"/> whose target has a key by now. After each statement: what a later one
    /// does to the member starts from the columns it has then. A value waits also for the parts that 'by (…)' names: those
    /// that never come are told by the rules of the schema, at the end of the file.
    /// </summary>
    public void JudgeLaterKeys()
    {
        foreach (var later in LaterKeys.OrderBy(x => x.Value.Location.TextSpan.Start).ToList())
        {
            var (owner, member) = later.Key;

            if (
                Database.References.TargetOf(owner, member) is not { } target
                || !EntityColumns.HasIdentity(target.Model)
                || (later.Value.Value is not null && LacksPart(owner, member))
            )
            {
                continue;
            }

            LaterKeys.Remove(later.Key);

            if (later.Value.Value is { } value)
            {
                JudgeConverted(owner, member, value, later.Value.Location);
            }
            else if (EntityColumns.HasCompositeKey(target.Model))
            {
                RefuseOtherColumns(owner, member, later.Value.Location);
            }
        }
    }

    /// <summary>Whether a part of 'by (…)' is not in the target yet, or is there and cannot be of a key, as an optional one.</summary>
    public bool LacksPart(ReplayedEntity owner, string member) =>
        Database
            .References.TargetsOf(owner, owner.Model)
            .SharedProblemOf(
                owner.Model,
                owner.Model.References.First(x => x.Name == member),
                Database.Convention
            )
            is { HoldsColumns: false };

    // As where the entity is there already: the relation has the one column that the value had, which holds what it held
    // (086). Not so for the size: a file that a database ran may have made it smaller, which 'apply' takes where the type
    // of the column stays the same.
    private void JudgeConverted(
        ReplayedEntity owner,
        string member,
        HeldColumn value,
        LocationInfo location
    )
    {
        var reference = owner.Model.References.First(x => x.Name == member);

        var own = Database
            .References.TargetsOf(owner, owner.Model)
            .ColumnsOf(owner.Model, reference, Database.Convention)
            .Own();

        if (reference.IsAllShared || own.Count > 1)
        {
            RefuseOtherColumns(owner, member, location);
        }
        else if (own.Count == 1)
        {
            new ColumnRetyping(this, owner).RefuseType(
                member,
                value,
                HeldColumn.Of(own[0]),
                location
            );
        }
    }

    /// <summary>Refuses to let a member be held by other columns than it was, which only a <c>declare</c> says.</summary>
    public void RefuseOtherColumns(ReplayedEntity owner, string member, LocationInfo location) =>
        Refuse(
            location,
            $"{owner.Name}.{member} would be held by other columns than it is; write it with 'declare'."
        );

    /// <summary>Refuses to make a value a relation that has no column of its own, or more than one (086).</summary>
    public void RefuseSeveralColumns(ReplayedEntity owner, string member, LocationInfo location) =>
        Refuse(
            location,
            $"{owner.Name}.{member} would be held by other columns than it is: a member becomes a relation that has one "
                + "column of its own. Leave the members that hold the key and add a relation that shares them, as in "
                + "'by (a shared, b shared with c)', or write it with 'declare'."
        );

    public void RefuseColumnType(string member, string from, string to, LocationInfo location) =>
        Report(
            new DiagnosticInfo(
                DiagnosticDescriptors.UnwrittenColumnTypeChange,
                location,
                new EquatableArray<string>([member, from, to])
            )
        );

    public void Report(DiagnosticInfo diagnostic) => _diagnostics.Add(diagnostic);

    /// <summary>Reports each problem at that place, and says whether one of them is an error.</summary>
    public bool RefuseForEach(IReadOnlyList<DiagnosticInfo> problems, LocationInfo location)
    {
        foreach (var problem in problems)
        {
            Report(problem with { Location = location });
        }

        return problems.Any(x => x.IsError);
    }

    public Trace Trace(LocationInfo location, string happened) =>
        new(Label, location.LineSpan.Start.Line + 1, happened);

    /// <summary>The module that the name is of: the one written with it, that in scope, or the only one.</summary>
    public string? ModuleNameOf(DeclarationName name)
    {
        if ((name.Module ?? Scope) is { } written)
        {
            return written;
        }

        if (Database.Modules.Count == 1)
        {
            return Database.Modules[0].Name;
        }

        Refuse(
            name.Location,
            Database.Modules.Count == 0
                ? $"There is no module for '{name.Name}'; write 'create module …' first."
                : $"Which module is '{name.Name}' of? Write 'module …', or 'module.{name.Name}'."
        );

        return null;
    }

    public ReplayedModule? LiveModule(string name, LocationInfo location)
    {
        if (Database.Module(name) is not { } module)
        {
            Refuse(location, $"There is no module '{name}'; 'create module {name}' makes it.");

            return null;
        }

        if (module.KeptSince is { } since)
        {
            Refuse(location, $"Module '{name}' is kept since {since}; restore it first.");

            return null;
        }

        return module;
    }

    /// <summary>The entity of that name, live or kept.</summary>
    public ReplayedEntity? Entity(DeclarationName name)
    {
        if (ModuleNameOf(name) is not { } moduleName)
        {
            return null;
        }

        var module = Database.Module(moduleName);

        if (module is not null && module.Entities.TryGetValue(name.Name, out var entity))
        {
            if (!entity.Model.IsExternalView)
            {
                return entity;
            }

            Refuse(
                name.Location,
                $"'{name.Name}' is an external view and no entity; write 'external view {name.Name}' whole, or 'drop view {name.Name}'."
            );

            return null;
        }

        Refuse(
            name.Location,
            Database.Gone.TryGetValue(
                QualifiedEntityName.From(moduleName, name.Name),
                out var trace
            )
                ? $"There is no entity '{name.Name}' in module '{moduleName}'; {trace}."
                : $"There is no entity '{name.Name}' in module '{moduleName}'."
        );

        return null;
    }

    /// <summary>The same, when it has to be live.</summary>
    public ReplayedEntity? LiveEntity(DeclarationName name)
    {
        if (Entity(name) is not { } entity)
        {
            return null;
        }

        if (entity.KeptSince is { } since)
        {
            Refuse(
                name.Location,
                $"Entity '{entity.Name}' is kept since {since}; write 'restore entity {entity.Name}' first."
            );

            return null;
        }

        return entity;
    }

    /// <summary>
    /// The entity that a reference means, wherever it is now. None, and why in <paramref name="problem"/>, while no
    /// entity of the name it is written with has shown up.
    /// </summary>
    public ReplayedEntity? Reached(
        ReplayedEntity owner,
        ReferenceModel reference,
        out string problem
    )
    {
        var target = Database.References.TargetOf(owner, reference.Name);
        problem = target is null ? NotInModule(owner, reference) : string.Empty;

        return target;
    }

    public static string NotInModule(ReplayedEntity owner, ReferenceModel reference)
    {
        var written = QualifiedTypeName.Parse(reference.TargetEntity);

        return $"{owner.Name}.{reference.Name} refers to {written.Name}, which is not in module "
            + $"'{written.Module ?? owner.Module.Name}'.";
    }
}

/// <summary>A member that waits for the key of an entity that a later statement creates.</summary>
/// <param name="Location">Where it was written so.</param>
/// <param name="Value">What it held as a value before; null where it was a reference.</param>
internal sealed record LaterKey(LocationInfo Location, HeldColumn? Value);
