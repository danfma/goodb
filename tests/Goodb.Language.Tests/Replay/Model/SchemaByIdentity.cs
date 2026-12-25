using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Language.Tests.Replay.Model;

// The schema of accepted migrations, told a second time and apart from the replay: every module, entity and member
// is an object of its own that the statements move about. A name is read once, by the statement that writes it. It
// refuses nothing, since it is given accepted files alone.
internal sealed class SchemaByIdentity
{
    private string? _scope;

    public List<ModuleObject> Modules { get; } = [];

    public List<EntityObject> Entities { get; } = [];

    public void Apply(MigrationFile file)
    {
        _scope = null;

        foreach (var statement in file.Statements)
        {
            Apply(statement);
        }
    }

    private void Apply(ChangeStatement statement)
    {
        switch (statement)
        {
            case ModuleScope x:
                _scope = x.Module.Name;

                break;
            case Declare x:
                foreach (var change in x.Changes)
                {
                    Apply(change);
                }

                break;
            case CreateModule x:
                _scope = x.Module.Name;
                Modules.Add(new ModuleObject { Name = x.Module.Name, Schema = x.Schema });

                break;
            case AlterModule x:
                if (x.RemovesSchema || x.Schema is not null)
                {
                    Module(x.Module.Name).Schema = x.Schema;
                }

                break;
            case RenameModule x:
                var renamed = Module(x.From.Name);
                _scope = _scope == renamed.Name ? x.To.Name : _scope;
                renamed.Name = x.To.Name;

                break;
            case CreateEntity x:
                Create(x);

                break;
            case AlterEntity x:
                Alter(x);

                break;
            case RenameEntity x:
                var moved = Entity(x.From);
                var to = Module(x.To.Module ?? moved.Module.Name);
                moved.Module = to;
                moved.Name = x.To.Name;

                break;
            case KeepDeclaration { Kind: DeclarationKind.Module } x:
                Module(x.Name.Name).IsKept = true;

                break;
            case KeepDeclaration x:
                Entity(x.Name).IsKept = true;

                break;
            case RestoreDeclaration { Kind: DeclarationKind.Module } x:
                Module(x.Name.Name).IsKept = false;

                break;
            case RestoreDeclaration x:
                Entity(x.Name).IsKept = false;

                break;
            case DropDeclaration { Kind: DeclarationKind.Module } x:
                Modules.Remove(Module(x.Name.Name));

                break;
            case DropDeclaration x:
                var dropped = Entity(x.Name);
                dropped.IsDropped = true;
                Entities.Remove(dropped);

                break;
        }

        Settle();
    }

    private void Create(CreateEntity statement)
    {
        var entity = new EntityObject
        {
            Module = Module(statement.Entity.Module ?? _scope),
            Name = statement.Entity.Name,
            Table = statement.Table,
            Schema = statement.Schema,
        };

        Entities.Add(entity);

        foreach (var declared in statement.Members)
        {
            var member = entity.Arrive(declared.Name);
            Declare(entity, member, declared.Parsed);
        }

        foreach (var constraint in statement.Constraints)
        {
            Add(entity, constraint, owner: null);
        }
    }

    private void Alter(AlterEntity statement)
    {
        var entity = Entity(statement.Entity);

        if (statement.Table is not null || statement.Schema is not null)
        {
            entity.Table = statement.Table;
            entity.Schema = statement.Schema;
        }

        foreach (var change in statement.Changes)
        {
            Change(entity, change);
            Settle();
        }
    }

    private void Change(EntityObject entity, MemberChange change)
    {
        switch (change)
        {
            case AddMember x:
                var added = entity.Arrive(x.Member.Name);
                Declare(entity, added, x.Member.Parsed);

                break;
            case AlterMember x:
                var altered = entity.Live(x.Member.Name);
                entity.Rules.RemoveAll(r =>
                    r.Owner == altered
                    || (
                        r.Owner is null
                        && r.Kind is RuleKind.Unique or RuleKind.Primary
                        && r.IsOver(altered)
                    )
                );
                Declare(entity, altered, x.Member.Parsed);

                break;
            case RestoreMember x:
                var restored = entity.Kept(x.Member.Name);
                restored.IsKept = false;
                restored.KeptUniques.Clear();
                Declare(entity, restored, x.Member.Parsed);

                break;
            case RenameMember x:
                var renaming = entity.Live(x.From.Name);
                renaming.Name = x.To.Name;
                entity.Adopt(renaming);

                break;
            case KeepMember x:
                Keep(entity, entity.Live(x.Member.Name));

                break;
            case DropMember x:
                var gone = entity.Members.Single(m => m.Name == x.Member.Name);
                entity.Members.Remove(gone);
                entity.Rules.RemoveAll(r => r.Over.Contains(gone));

                break;
            case AddEntityAnnotation x:
                Add(entity, x.Constraint, owner: null);

                break;
            case RemoveTable:
                entity.Table = null;
                entity.Schema = null;

                break;
            case RemoveUnique x:
                Remove(entity, x);

                break;
            case RemovePrimary x:
                var members = x.Members.Select(m => entity.Named(m.Name)).ToList();
                var marked = entity
                    .Rules.Where(r => r.Kind == RuleKind.Primary && r.Owner is not null)
                    .Select(r => r.Owner!)
                    .ToHashSet();
                var isMarked = marked.Count > 0 && marked.SetEquals(members);
                entity.Rules.RemoveAll(r =>
                    r.Kind == RuleKind.Primary
                    && (r.Owner is null ? r.Over.SequenceEqual(members) : isMarked)
                );

                break;
            case RemoveCheck x:
                entity.Rules.RemoveAll(r => r.Kind == RuleKind.Check && r.Name == x.Name);

                break;
            case RemoveConstraintByName x:
                var named = entity.Rules.Where(r => Same(entity.NameOf(r), x.Name)).ToList();
                entity.Rules.RemoveAll(named.Contains);

                foreach (var member in entity.Members)
                {
                    member.KeptUniques.RemoveAll(u => Same(u, x.Name));
                }

                break;
        }
    }

    private static void Remove(EntityObject entity, RemoveUnique removal)
    {
        var names = removal.Members.Select(x => x.Name).ToList();
        var members = names.Select(entity.Named).ToList();

        var matched = entity
            .Rules.Where(r =>
                r.Kind == RuleKind.Unique
                && (
                    r.Owner is null
                        ? r.Over.SequenceEqual(members)
                        : members.Count == 1 && r.Owner == members[0]
                )
                && (removal.Name is null || Same(entity.NameOf(r), removal.Name))
            )
            .ToList();

        if (matched.Count > 0)
        {
            entity.Rules.RemoveAll(matched.Contains);
        }
        else
        {
            members[0].KeptUniques.RemoveAll(u => removal.Name is null || u == removal.Name);
        }
    }

    private static void Keep(EntityObject entity, MemberObject member)
    {
        member.KeptColumn = entity.ColumnOf(member);
        member.KeptUniques.AddRange(
            entity
                .Rules.Where(r => r.Kind == RuleKind.Unique && r.IsOver(member))
                .Select(entity.NameOf)
                .Distinct()
                .ToList()
        );
        entity.Rules.RemoveAll(r => r.Over.Contains(member));
        member.IsKept = true;
    }

    // What the statement writes of a member. A reference takes the entity that has the name it writes, in the module
    // of its owner; without one it keeps a target of that name, or waits for one.
    private void Declare(EntityObject entity, MemberObject member, ParsedMember declared)
    {
        switch (declared)
        {
            case ValueMember value:
                member.Column = value.Property.NameOverride;
                member.IsReference = false;
                member.Target = null;
                member.Waits = null;

                foreach (var constraint in value.Property.Constraints)
                {
                    Add(entity, constraint, member);
                }

                break;
            case ReferenceMember reference:
                var written = reference.Reference.TargetEntity;
                var found = Find(entity.Module, written);
                var wasTarget = member.IsReference && member.Target?.Name == written;
                member.Column = reference.Reference.NameOverride;
                member.IsReference = true;
                member.Target = found ?? (wasTarget ? member.Target : null);
                member.Waits = member.Target is null ? written : null;

                break;
        }
    }

    private static void Add(EntityObject entity, ConstraintModel constraint, MemberObject? owner)
    {
        if (constraint.Kind == ConstraintKind.Concurrency)
        {
            return;
        }

        var kind = constraint.Kind switch
        {
            ConstraintKind.Unique => RuleKind.Unique,
            ConstraintKind.Primary => RuleKind.Primary,
            ConstraintKind.Check => RuleKind.Check,
            _ => RuleKind.OfOneMember,
        };

        // A check names what its expression reads, which in these migrations is one member.
        var over = owner is not null ? [owner] : constraint.Targets.Select(entity.Named).ToList();

        if (kind == RuleKind.Check && owner is null && constraint.Check is { } check)
        {
            over = check
                .DescendantsAndSelf()
                .OfType<NameExpression>()
                .Select(x => entity.Named(x.Segments[0].Text))
                .Distinct()
                .ToList();
        }

        entity.Rules.Add(
            new RuleObject
            {
                Kind = kind,
                Over = over,
                Name = constraint.SqlName,
                Owner = owner,
            }
        );
    }

    // Those that waited for an entity take it once one of their module has the name.
    private void Settle()
    {
        foreach (var entity in Entities)
        {
            foreach (var member in entity.Members.Where(x => x.Waits is not null))
            {
                if (Find(entity.Module, member.Waits!) is { } target)
                {
                    member.Target = target;
                    member.Waits = null;
                }
            }
        }
    }

    private EntityObject? Find(ModuleObject module, string name) =>
        Entities.FirstOrDefault(x => x.Module == module && x.Name == name);

    private ModuleObject Module(string? name) =>
        name is null ? Modules.Single() : Modules.Single(x => x.Name == name);

    private EntityObject Entity(DeclarationName name)
    {
        var module = Module(name.Module ?? _scope);

        return Find(module, name.Name)
            ?? throw new InvalidOperationException($"No entity {module.Name}.{name.Name}.");
    }

    private static bool Same(string one, string other) =>
        string.Equals(one, other, StringComparison.OrdinalIgnoreCase);
}
