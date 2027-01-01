using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The tables of a replayed state. A state in the middle of a migration may lack what a later statement brings: the
/// target of a reference, or a member that a constraint names. The target is then looked for in the states after it, and
/// a constraint waits for its members.
/// </summary>
internal static class PhysicalLowering
{
    /// <param name="state">The state whose tables are wanted.</param>
    /// <param name="later">The states after it in its migration, in order.</param>
    /// <param name="convention">The naming convention of the migrations.</param>
    /// <param name="earlier">The states before it in its migration, the latest first.</param>
    public static IReadOnlyList<PhysicalTable> TablesOf(
        SchemaState state,
        IEnumerable<NearbyState> later,
        NamingConvention convention,
        IEnumerable<NearbyState> earlier
    ) => TablesOf(state, later, earlier, convention, areExternal: false);

    /// <summary>
    /// The tables of the external entities of a state, as their declarations say they are (049). No statement is written
    /// of them: they are what a database is looked at for.
    /// </summary>
    public static IReadOnlyList<PhysicalTable> ExternalTablesOf(
        SchemaState state,
        NamingConvention convention
    ) => TablesOf(state, [], [], convention, areExternal: true);

    /// <summary>
    /// The identities of the entities whose tables a step of the migrations makes or changes: those that they manage
    /// after it and did not manage as they are before it.
    /// </summary>
    public static IEnumerable<int> ShapedBetween(
        SchemaState before,
        SchemaState after,
        NamingConvention convention
    )
    {
        var unchanged = ManagedIn(before, convention).ToHashSet();

        return ManagedIn(after, convention).Where(x => !unchanged.Contains(x)).Select(x => x.Id);
    }

    private static IEnumerable<(int Id, EntityModel Model)> ManagedIn(
        SchemaState state,
        NamingConvention convention
    ) =>
        StateEntity
            .AllOf(state, convention)
            .Where(x => !x.Model.IsExternal)
            .Select(x => (x.Id, x.Model));

    // The table of an external entity is there for what refers to it, and nothing is done to it (049).
    private static IReadOnlyList<PhysicalTable> TablesOf(
        SchemaState state,
        IEnumerable<NearbyState> later,
        IEnumerable<NearbyState> earlier,
        NamingConvention convention,
        bool areExternal
    )
    {
        var now = StateEntity.AllOf(state, convention).ToList();
        var targets = new StateTargets(now, state.Targets, later.Select(x => x.State), convention);
        var kept = state.Columns.ToLookup(x => (x.Module, x.Entity));
        var borrowed = new BorrowedColumns(earlier, later, convention);

        var tables = now.Where(x => x.Model.IsExternal == areExternal)
            .Select(x =>
                TableOf(
                    x,
                    targets,
                    kept[(x.Module, x.Model.Name)],
                    borrowed,
                    convention,
                    state.Database
                )
            )
            .ToList();

        var byId = tables.ToLookup(x => x.Id);

        return [.. tables.Select(x => WithoutUnreachableKeys(x, byId))];
    }

    // The key of a reference that waits, to a target that is there, is one that does not fit it yet. It stays only
    // while the table has its columns and the target has those that it names under a key or a 'unique'; else it goes
    // before them.
    private static PhysicalTable WithoutUnreachableKeys(
        PhysicalTable table,
        ILookup<int, PhysicalTable> tables
    )
    {
        var columns = table.Columns.Select(x => x.Definition.Name).ToHashSet();

        // A target that is not among these comes later, or is external and loses nothing.
        var gone = table
            .AwaitedForeignKeys.Where(x =>
                !x.Definition.Columns.All(y => columns.Contains(y.Column))
                || tables[x.TargetId].Any() && !tables[x.TargetId].Any(y => HasTheKeyOf(y, x))
            )
            .ToList();

        return gone.Count == 0
            ? table
            : table with
            {
                AwaitedForeignKeys = [.. table.AwaitedForeignKeys.Except(gone)],
                References = table.References.Where(x => gone.All(y => y.Member != x)).ToHashSet(),
            };
    }

    private static bool HasTheKeyOf(PhysicalTable target, PhysicalForeignKey key) =>
        target.Constraints.Any(x =>
            x.Kind is ConstraintIrKind.PrimaryKey or ConstraintIrKind.Unique
            && x.Columns.ToHashSet().SetEquals(key.Definition.Columns.Select(y => y.Referenced))
        );

    private static PhysicalTable TableOf(
        StateEntity entity,
        StateTargets targets,
        IEnumerable<KeptColumn> keptColumns,
        BorrowedColumns borrowedColumns,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var written = EntityReferences.Of(entity, targets, convention);
        var (model, references) = (written.Model, written.References);
        var waiting = borrowedColumns.Of(written);

        // Under the same names they are those that it had, of the types that the key has now.
        var borrowed = waiting
            .Where(x => !NamesOf(x.Value).SequenceEqual(NamesOf(FallbackOf(x.Key))))
            .ToDictionary(x => x.Key, x => x.Value);

        var referred =
            borrowed.Count == 0
                ? written.Targets
                : ReferenceTargets.OfKept(written.Declared, borrowed);

        var lowered = TableLowering.BuildCreateTable(
            WithoutUnready(model, entity.IsKept, referred, convention, database),
            entity.Schema,
            convention,
            referred,
            entity.Sessions,
            entity.Functions
        );

        var (columns, keys) = Resolved(model, lowered, references, referred, waiting, convention);

        var held = PartsOf(model, references, targets, referred, convention);

        var declared = lowered with
        {
            Columns = columns,
            ForeignKeys = null,
            Entity = $"{entity.Module}.{model.Name}",
        };

        var kept = keptColumns.ToList();

        var table = new PhysicalTable(
            entity.Id,
            entity.Module,
            declared,
            [
                .. columns.Select(x =>
                    held.TryGetValue(x.Name, out var part)
                        ? new PhysicalColumn(x.Member!, x, part.Part) { Path = part.Path }
                        : new PhysicalColumn(x.Member!, x)
                ),
                .. kept.SelectMany(x => Columns(x, convention, entity.Functions)),
            ],
            [.. FoldedConstraints.DeclaredBy(declared), .. UniquesOf(kept)],
            entity.IsKept
                ? new HashSet<string>()
                : references
                    .Select(x => x.Member)
                    .Where(x => HasWhatItRefersTo(model, x, referred, convention))
                    .Select(x => x.Name)
                    .ToHashSet(),
            [.. keys.Where(x => x.Wait is ForeignKeyWait.None)]
        )
        {
            EntityId = entity.OwnerId ?? entity.Id,
            External = model.IsExternal ? model : null,
            IndexName = x =>
                IndexDefinitions.NameOf(model, x, declared.Table.Name, referred, convention),
            AwaitedForeignKeys = entity.IsKept
                ? []
                : [.. keys.Where(x => x.Wait is not ForeignKeyWait.None)],
        };

        // The reference of an item to its owner is named after the owner, which a rename of the owner is not to
        // make another member (048).
        return model.CollectionOwner is { } owner
            ? table.WithMember(CollectionTables.BackReferenceName(owner), "$owner")
            : table;

        IReadOnlyList<ReferenceColumn> FallbackOf(string member) =>
            written.ColumnsOf(model.References.First(x => x.Name == member), convention);
    }

    private static IEnumerable<string> NamesOf(IReadOnlyList<ReferenceColumn> columns) =>
        columns.Own().Select(x => x.Column);

    // The part of the key that each column of a reference to a key of several holds, by the column.
    private static Dictionary<string, (string Part, EquatableArray<MemberKey> Path)> PartsOf(
        EntityModel model,
        IReadOnlyList<StateReference> references,
        StateTargets targets,
        ReferenceTargets referred,
        NamingConvention convention
    ) =>
        references
            .Select(x => (Reference: x, Columns: referred.ColumnsOf(model, x.Member, convention)))
            .Where(x => IsPartOfAKey(x.Reference, referred, x.Columns))
            .SelectMany(x =>
                x.Columns.Own()
                    .Select(column =>
                        (
                            column.Column,
                            column.Referenced,
                            Path: MembersAlong(x.Reference.Target?.Entity, column.Path, targets)
                        )
                    )
            )
            .ToDictionary(x => x.Column, x => (x.Referenced, x.Path));

    // Whether what a reference holds is part of a key of several columns. A kept one says what it was when it was kept.
    private static bool IsPartOfAKey(
        StateReference reference,
        ReferenceTargets referred,
        IReadOnlyList<ReferenceColumn> columns
    ) =>
        reference.Frozen is { } kept
            ? kept.Referenced.Length > 0 || columns.Own().Count > 1
            : ReferredKey.IsNamedByParts(
                reference.Member,
                referred.Target(reference.Member),
                columns
            );

    // Whether the target has the constraint over what a reference shares of it, which a migration may take away before
    // the reference goes, or give later: without it there is no foreign key.
    private static bool HasWhatItRefersTo(
        EntityModel model,
        ReferenceModel member,
        ReferenceTargets referred,
        NamingConvention convention
    ) =>
        referred.SharedProblemOf(model, member, convention)
            is not { Kind: SharedProblemKind.NoUnique };

    // Each member of the path in the entity that has it; none when an entity of the path is not there.
    private static EquatableArray<MemberKey> MembersAlong(
        StateEntity? target,
        IReadOnlyList<string> path,
        StateTargets targets
    )
    {
        var members = new List<MemberKey>();
        var entity = target;

        foreach (var name in path)
        {
            if (entity is null)
            {
                return new EquatableArray<MemberKey>([]);
            }

            members.Add(new MemberKey(entity.Id, name));
            var next = entity.Model.References.FirstOrDefault(x => x.Name == name);
            entity = next is null ? null : targets.Of(entity.Name, next)?.Entity;
        }

        return new EquatableArray<MemberKey>([.. members]);
    }

    // The columns of the references typed by the keys they are really of, and the foreign keys to the targets that are
    // there.
    private static (List<ColumnDef>, List<PhysicalForeignKey>) Resolved(
        EntityModel model,
        CreateTableStatement lowered,
        IReadOnlyList<StateReference> references,
        ReferenceTargets referred,
        IReadOnlyDictionary<string, IReadOnlyList<ReferenceColumn>> waiting,
        NamingConvention convention
    )
    {
        var columns = lowered.Columns.ToList();
        var foreignKeys = new List<PhysicalForeignKey>();

        foreach (var reference in references)
        {
            var (member, frozen, target) = reference;
            var parts = referred.ColumnsOf(model, member, convention);
            var own = parts.Own();
            var isComposite = IsPartOfAKey(reference, referred, parts);

            var hasKey =
                target is { Entity: var found }
                && (member.HasExplicitKey || EntityColumns.HasIdentity(found.Model));

            if (
                hasKey
                && target is { Entity: var there, IsThere: var isThere }
                && HasWhatItRefersTo(model, member, referred, convention)
            )
            {
                // The key of one that does not fit yet waits too, over the columns that it fits with: one that the
                // database has stays as it is, and none is made of what the reference falls back to.
                var isWaiting = waiting.TryGetValue(member.Name, out var fitting);

                var wait =
                    isWaiting ? ForeignKeyWait.ForReferenceToFit
                    : isThere ? ForeignKeyWait.None
                    : ForeignKeyWait.ForTarget;

                foreignKeys.Add(
                    ForeignKeyOf(model, member, fitting ?? parts, there, wait, convention)
                );
            }

            foreach (var part in own)
            {
                var at = columns.FindIndex(x => x.Name == part.Column);

                var was = !isComposite
                    ? frozen?.Parts.FirstOrDefault()
                    : frozen?.Parts.FirstOrDefault(x => x.Referenced == part.Referenced);

                if ((hasKey ? part.DslType : was?.Type) is { } type)
                {
                    columns[at] = columns[at] with
                    {
                        DslType = GoodbType.From(type),
                        ColumnType = hasKey ? part.ColumnType : was?.ColumnType,
                    };
                }
            }
        }

        return (columns, foreignKeys);
    }

    private static PhysicalForeignKey ForeignKeyOf(
        EntityModel model,
        ReferenceModel member,
        IReadOnlyList<ReferenceColumn> parts,
        StateEntity target,
        ForeignKeyWait wait,
        NamingConvention convention
    )
    {
        var table = EntityTables.NameOf(model, convention);

        var definition = ForeignKeys.DefinitionOf(
            model,
            table,
            member,
            parts,
            TableRefOf(target, convention)
        );

        var targetMembers = member.HasExplicitKey
            ? member.KeyParts.Select(x => PartName.MemberOf(x.Part)).Distinct()
            : EntityColumns.KeyMemberNames(target.Model);

        return new PhysicalForeignKey(member.Name, definition, target.Id, [.. targetMembers])
        {
            SharedMembers = [.. member.SharedParts.Select(x => x.SharedWith!)],
            Wait = wait,
        };
    }

    private static IEnumerable<ConstraintDef> UniquesOf(IEnumerable<KeptColumn> kept) =>
        kept.SelectMany(x =>
            x.Uniques.Select(name => new ConstraintDef(
                ConstraintIrKind.Unique,
                [.. x.Parts.Select(part => part.Column)],
                null,
                name
            ))
        );

    // Without the checks that do not type in the middle of a migration, as one over a member whose type a later
    // statement of the file takes it away with, and without what names a part that a reference does not have yet.
    private static EntityModel WithoutUnready(
        EntityModel model,
        bool isKept,
        ReferenceTargets referred,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var members = EntityColumns.ConstraintMembers(model, referred, convention);

        var named = EntityColumns.ColumnsByMember(
            model,
            x => referred.ColumnsOf(model, x, convention),
            convention
        );

        // The columns of a kept table stay when a part of the key of what it referred to is renamed, or leaves it (096).
        // An expression that is not ready makes no index by itself (101, 106).
        bool HasColumns(IndexMember member) =>
            member.IsExpression
            || named.ContainsKey(member.Name)
            || (isKept && member.HeldColumns.Count > 0);

        var typed = model.WithoutIndexes(x =>
            !x.Members.All(HasColumns)
            // Refused at the end of the file, unless a later statement took it away.
            || x.Include.Any(m => m.IsPart)
            || (x.Method is { } method && !IndexAccessMethod.Exists(method))
            || (
                x.Where is not null
                && CheckDefinition.ConditionOfIndex(
                    x,
                    model.Name,
                    members,
                    convention,
                    database,
                    []
                )
                    is null
            )
        );

        return typed.WithoutConstraints(
            (constraint, _) =>
                constraint.Targets.Any(x => !named.ContainsKey(x))
                || constraint.Check is not null
                    && CheckDefinition.Condition(
                        constraint,
                        model.Name,
                        members,
                        convention,
                        database,
                        []
                    )
                        is null
        );
    }

    private static TableRef TableRefOf(StateEntity entity, NamingConvention convention) =>
        EntityTables.Of(entity.Model, entity.Schema, convention);

    // A kept column is nullable and keeps the default that new rows had.
    private static IEnumerable<PhysicalColumn> Columns(
        KeptColumn kept,
        NamingConvention convention,
        DeclaredFunctions functions
    ) =>
        kept.Parts.Select(part =>
        {
            var member = new PropertyModel(
                kept.Member,
                part.Type,
                part.Type,
                IsNullable: true,
                IsPrimary: false,
                kept.IsConcurrency
            )
            {
                Default = kept.Default,
                Place = ValueCollectionType.StorageOfColumnType(part.Type),
            };

            var definition = new ColumnDef(
                part.Column,
                GoodbType.From(part.Type),
                NotNull: false,
                PrimaryKey: false,
                ColumnDefaults.Of(member),
                kept.Member
            )
            {
                ColumnType = part.ColumnType,
                CallDefault = functions.CallOf(member),
            };

            return new PhysicalColumn(kept.Member, definition, part.Referenced);
        });
}
