using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// One migration while it is replayed: the module of its names, what it is refused for (ORM236), and what only its end
/// can judge.
/// </summary>
internal sealed class ReplayedMigration
{
    private readonly List<DiagnosticInfo> _diagnostics = [];

    public ReplayedMigration(ReplayedDatabase database, string path)
    {
        Database = database;
        Path = path;
        ReferenceFills = [];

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
    /// The entity that a reference has to reach at the end, where a move to another module could make its name mean
    /// another one.
    /// </summary>
    public Dictionary<(ReplayedEntity Owner, string Member), ReplayedEntity> Bindings { get; } = [];

    /// <summary>The values for existing rows of the references, whose type is that of the key at the end.</summary>
    public Dictionary<(ReplayedEntity Owner, string Member), MemberDefault> ReferenceFills { get; }

    public void Refuse(LocationInfo location, string problem) =>
        Report(
            new DiagnosticInfo(
                DiagnosticDescriptors.StatementDoesNotFit,
                location,
                new EquatableArray<string>([problem])
            )
        );

    public void Report(DiagnosticInfo diagnostic) => _diagnostics.Add(diagnostic);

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
                ? $"There is no module for '{name.Name}'; write 'create module …;' first."
                : $"Which module is '{name.Name}' of? Write 'module …;', or 'module.{name.Name}'."
        );

        return null;
    }

    public ReplayedModule? LiveModule(string name, LocationInfo location)
    {
        if (Database.Module(name) is not { } module)
        {
            Refuse(location, $"There is no module '{name}'; 'create module {name};' makes it.");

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
            return entity;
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
                $"Entity '{entity.Name}' is kept since {since}; write 'restore entity {entity.Name};' first."
            );

            return null;
        }

        return entity;
    }

    /// <summary>
    /// The entity that a reference reaches: one that its module declares, live or kept, and the one it reached before a
    /// move. None, and why in <paramref name="problem"/>.
    /// </summary>
    public ReplayedEntity? Reached(
        ReplayedEntity owner,
        ReferenceModel reference,
        out string problem
    )
    {
        problem = string.Empty;

        if (!owner.Module.Entities.TryGetValue(reference.TargetEntity, out var target))
        {
            problem =
                $"{owner.Name}.{reference.Name} refers to {reference.TargetEntity}, which is not in module "
                + $"'{owner.Module.Name}'.";

            return null;
        }

        if (Bindings.TryGetValue((owner, reference.Name), out var bound) && bound != target)
        {
            problem =
                $"{owner.Name}.{reference.Name} referred to {bound.QualifiedName}, and its name now means another "
                + $"entity of module '{owner.Module.Name}'; drop or keep the member first.";

            return null;
        }

        return target;
    }
}
