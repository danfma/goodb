using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The changes of the block of an entity that the migrations have, live or kept (specs/031, "What <c>create</c>
/// writes"). What a table says once it is renamed or moved is a statement of its own.
/// </summary>
internal sealed class EntityChanges
{
    public const string MayFail =
        "Rows that exist may not satisfy this; apply fails then (ORM244).";

    /// <summary>What a statement over a column that the database computes does to the table, with no row lost.</summary>
    public const string WritesTheTableAgain =
        "The database computes it for each row: the table is written again, and is locked meanwhile.";

    private readonly EntityPair _pair;
    private readonly DeclaredMembers _declared;
    private readonly RemovalPlaces _places;
    private readonly SchemaShape _project;
    private readonly NamingConvention _convention;
    private readonly BlockChanges _changes = new();
    private readonly PolicyLines _policies;

    private EntityChanges(
        EntityPair pair,
        DeclaredMembers declared,
        RemovalPlaces places,
        SchemaShape project,
        ReplayedSchema replayed,
        NamingConvention convention
    )
    {
        _convention = convention;
        _pair = pair;
        _declared = declared;
        _places = places;
        _project = project;
        _policies = PolicyLines.Between(pair, replayed, project);
    }

    private EntityShape Source => _pair.Source;

    private EntityShape Target => _pair.Target;

    public static BlockChanges Of(
        EntityPair pair,
        DeclaredMembers declared,
        RemovalPlaces places,
        SchemaShape project,
        ReplayedSchema replayed,
        NamingConvention convention
    )
    {
        var whole = new EntityChanges(pair, declared, places, project, replayed, convention);
        var computed = ComputedMembers.Of(pair, whole.ChangesEarly, whole.IsFilledLater);

        var changes = new EntityChanges(
            computed.Without(pair),
            declared,
            places,
            project,
            replayed,
            convention
        );

        changes.Separate(pair, computed);
        changes.Plan(computed.Late);

        return changes._changes;
    }

    // The columns that the database computes, and that go before the others change.
    private void Separate(EntityPair whole, ComputedMembers computed)
    {
        // A kept entity is not there to be altered before the 'declare' that it is restored in.
        var early = _pair.IsRestored ? RemovalPlace.AheadOfKeys : RemovalPlace.AheadOfExternals;

        foreach (var member in computed.Early)
        {
            _changes.Remove(early, Dropping(member), isDeclared: false);
        }

        foreach (var member in computed.Leaving)
        {
            _changes.Remove(RemovalPlace.OwnBlock, Dropping(member), isDeclared: false);
        }

        foreach (var member in computed.OverValues)
        {
            _changes.LeaveUndecided(ComputedMembers.DecisionOn(whole, member));
        }
    }

    // Whether the member is changed or let go of before the block of the entity.
    private bool ChangesEarly(string member) =>
        _declared.Has(member)
        || Target.Member(member) is null
            && Source.Member(member) is { } gone
            && PlaceOfKeeping(gone) != RemovalPlace.OwnBlock;

    private bool IsFilledLater(string name) =>
        Target.Member(name) is { IsComputed: false } member
        && (
            Source.Member(name) is { } old ? old.IsNullable && IsStagedOverRows(member)
            : _pair.KeptColumn(name) is not null ? IsStagedOverRows(member)
            : IsStaged(member)
        );

    private void Plan(IReadOnlyList<string> late)
    {
        var added = _pair.AddedMembers.ToList();
        var restored = _pair.RestoredMembers.ToList();
        var gone = _pair.Difference.GoneMembers;
        var altered = Target.Members.Where(IsAltered).ToList();
        var staged = added.Where(x => x.IsComputed ? late.Contains(x.Name) : IsStaged(x)).ToList();

        var constraints = ConstraintChanges.Between(
            _pair,
            altered,
            [.. added, .. restored],
            _convention
        );

        foreach (var member in altered.Where(x => !x.IsComputed))
        {
            Alter(member, constraints);
        }

        foreach (var member in restored)
        {
            Restore(member, constraints);
        }

        foreach (var member in added.Where(x => !x.IsComputed))
        {
            Add(member, gone, staged.Contains(member), constraints);
        }

        foreach (var member in altered.Where(x => x.IsComputed))
        {
            Compute("alter", member, isLate: false);
        }

        foreach (var member in added.Where(x => x.IsComputed))
        {
            Compute("add", member, staged.Contains(member));
        }

        foreach (var member in gone)
        {
            Keep(member);
        }

        Constrain(
            constraints,
            late,
            staged,
            [.. added, .. restored, .. altered],
            gone.Any(x => !_policies.Holds(x.Name) && PlaceOfKeeping(x) == RemovalPlace.WithOwnKey)
        );

        Index([.. gone.Select(x => x.Name)], late);
        CollectionTableChanges.Write(_pair, _convention, _changes);

        WritePolicies(gone);
    }

    private void WritePolicies(IReadOnlyList<MemberShape> gone)
    {
        // A reference that a policy holds leaves before the external entities, and the policy before it.
        var isPolicyAhead = gone.Any(x =>
            _policies.Holds(x.Name) && PlaceOfKeeping(x) == RemovalPlace.AheadOfExternals
        );

        foreach (var line in _policies.Removals())
        {
            if (isPolicyAhead)
            {
                _changes.Remove(RemovalPlace.AheadOfExternals, line, isDeclared: false);
            }
            else
            {
                _changes.Add(BlockPosition.Constraint, line);
            }
        }

        foreach (var line in _policies.Lines())
        {
            _changes.Add(BlockPosition.Constraint, line);
        }
    }

    // After what it is computed from, and before that goes which it was computed from.
    private void Compute(string verb, MemberShape member, bool isLate)
    {
        var line = ChangeLine.Writing(
            verb,
            DeclarationText.Member(Target.Model, member.Name),
            comments: [WritesTheTableAgain]
        );

        if (isLate)
        {
            _changes.Complete(line, needsFill: false);
        }
        else
        {
            _changes.Add(BlockPosition.Computation, line, member: member.Name);
        }
    }

    // What names a column that the database computes stands after it, which a 'declare' does not make.
    private bool NamesComputed(IEnumerable<string> members) =>
        members.Any(x => Target.Member(x) is { IsComputed: true });

    private bool IsAltered(MemberShape member)
    {
        if (Source.Member(member.Name) is not { } old)
        {
            return false;
        }

        // What a 'declare' says is restated even unchanged: a reference takes the type of the new key.
        if (old != member || (_declared.Has(member.Name) && member.IsReference))
        {
            return true;
        }

        // A reference has its constraints at the entity, so none of them asks for the member to be restated.
        return !member.IsReference
            && (
                Target
                    .ConstraintsOf(member.Name)
                    .Where(x => ConstraintChanges.IsRestated(x, Target, member.Name))
                    .Any(x => !Source.Constraints.Any(x.IsSameAs))
                || Source
                    .ConstraintsOf(member.Name)
                    .Where(x => ConstraintChanges.IsOfTheMember(x, Source, member.Name))
                    .Any(x => !Target.Constraints.Any(x.IsSameAs))
            );
    }

    // Where no one value fills the rows, the member is added optional, filled, then required.
    private bool IsStaged(MemberShape member) =>
        !member.IsAllShared
        && !_declared.Has(member.Name)
        && (!member.IsNullable || member.Default is not null)
        // A function gives each row its own value, or the database refuses the migration.
        && member.CallDefault is null
        && !OneValueFills(member);

    // The same of a column that is there, where a default fills no row that has none.
    private bool IsStagedOverRows(MemberShape member) =>
        !member.IsAllShared
        && !_declared.Has(member.Name)
        && !member.IsNullable
        && !OneValueFills(member);

    // A unique column does not take one value in two rows, and some types have no literal to write.
    private bool OneValueFills(MemberShape member) =>
        (member.IsReference || GoodbType.From(member.Type).HasLiteral)
        && !Target
            .ConstraintsOf(member.Name)
            .Any(x => x.Role is ConstraintRole.Unique or ConstraintRole.PrimaryKey)
        && !Target.Indexes.Any(x => x.IsUniqueOver(member.Name));

    private void Alter(MemberShape member, ConstraintChanges constraints)
    {
        var old = Source.Member(member.Name)!;
        var isDeclared = _declared.Has(member.Name);
        var isFilled = !member.IsAllShared && !isDeclared && old.IsNullable && !member.IsNullable;

        var isRenamed = !old.Columns.SequenceEqual(member.Columns);
        var renameComments = isRenamed ? SqlComments() : [];

        if (isFilled && IsStagedOverRows(member))
        {
            _changes.Add(
                BlockPosition.Alteration,
                ChangeLine.Writing(
                    "alter",
                    Optional(member, hasDefault: true),
                    comments: renameComments.Count > 0 ? renameComments : null
                ),
                member: member.Name
            );

            Finish(member, constraints);

            return;
        }

        var text = DeclarationText.Member(Target.Model, member.Name);
        var comments = AlterationComments(isFilled, renameComments);

        _changes.Add(
            BlockPosition.Alteration,
            ChangeLine.Writing("alter", text, Fill(isFilled), comments.Count > 0 ? comments : null),
            isDeclared,
            member.Name
        );
    }

    private static List<string> AlterationComments(
        bool isFilled,
        IReadOnlyList<string> renameComments
    ) =>
        [
            .. isFilled
                ? ["Rows that exist may hold no value; give them one."]
                : Array.Empty<string>(),
            .. renameComments,
        ];

    private void Restore(MemberShape member, ConstraintChanges constraints)
    {
        var isDeclared = _declared.Has(member.Name);
        var isStaged = IsStagedOverRows(member);
        var isFilled =
            !isDeclared && !member.IsNullable && !isStaged && !HasEmptyForMissing(member);

        var text = isStaged
            ? Optional(member, hasDefault: false)
            : DeclarationText.Member(Target.Model, member.Name);

        var kept = _pair.KeptColumn(member.Name)!;

        // The 'unique' that stayed on the column goes, unless the member says it again under its name.
        var unsaid = kept.Uniques.Where(unique =>
            !Target.ConstraintsOf(member.Name).Any(x => x.DatabaseName == unique)
        );

        foreach (var unique in unsaid)
        {
            _changes.Add(
                BlockPosition.Removal,
                new ChangeLine($"remove constraint {GoodbqlText.Quoted(unique)}"),
                isDeclared
            );
        }

        _changes.Add(
            BlockPosition.Restoration,
            ChangeLine.Writing("restore", text, Fill(isFilled), RestoreComments(member)),
            isDeclared,
            member.Name
        );

        if (isStaged)
        {
            Finish(member, constraints);
        }
    }

    private IReadOnlyList<string> RestoreComments(MemberShape member)
    {
        var kept = _pair.KeptColumn(member.Name)!;

        if (member.IsReference)
        {
            return
            [
                .. KeptPartNames.WarningOf(kept),
                .. OrphanQuery.WarningOf(
                    Target,
                    member,
                    _project.Entity(Target.Module, member.Type)!,
                    _convention
                ),
            ];
        }

        // The default stays with a kept column, so the database gave it to the rows written meanwhile.
        var held = kept.Default is not null || kept.IsConcurrency ? "its default" : "no value";

        return
        [
            member switch
            {
                { IsNullable: true } =>
                    "The column comes back with the data it was kept with, which may be out of date.",
                _ when HasEmptyForMissing(member) =>
                    "The column comes back with its data; rows written meanwhile hold an empty collection.",
                _ => $"The column comes back with its data; rows written meanwhile hold {held}.",
            },
        ];
    }

    private void Add(
        MemberShape member,
        IReadOnlyList<MemberShape> gone,
        bool isStaged,
        ConstraintChanges constraints
    )
    {
        var isDeclared = _declared.Has(member.Name);

        var isRequired =
            !member.IsNullable
            && member.Default is null
            && member.CallDefault is null
            && !member.IsConcurrency
            && !member.IsGenerated;

        var comments = Suggestions(member, gone);

        if (isStaged)
        {
            AddOptional(member, comments);
            Finish(member, constraints);

            return;
        }

        AddAsDeclared(member, comments, isDeclared, isRequired);
    }

    // The first stage of a member that the rows are filled for before it is as the project declares it.
    private void AddOptional(MemberShape member, IReadOnlyList<string> comments)
    {
        _changes.Add(
            BlockPosition.Addition,
            ChangeLine.Writing("add", Optional(member, hasDefault: false), comments: comments),
            member: member.Name
        );
    }

    private MemberText Optional(MemberShape member, bool hasDefault) =>
        DeclarationText.Member(Target.Model, member.Name, isNullable: true, hasDefault);

    private void AddAsDeclared(
        MemberShape member,
        List<string> comments,
        bool isDeclared,
        bool isRequired
    )
    {
        // No one value fills the columns of a reference with several own columns, nor an all-shared reference.
        var isFilled = !member.IsAllShared && !isDeclared && isRequired && member.Parts.Count <= 1;
        var text = DeclarationText.Member(Target.Model, member.Name);

        if (member.IsAllShared && !isDeclared)
        {
            comments.Add(MayFail);
        }
        else if (isFilled)
        {
            // A reference is offered with its 'by (…)', so that the declaration can be pasted (086).
            var offered = member.IsReference
                ? Optional(member, hasDefault: false).Signature
                : $"{member.Name}: {member.Type}{member.Size}?";

            comments.Add($"Existing rows need a value, or make it optional: `{offered}`.");
        }

        _changes.Add(
            BlockPosition.Addition,
            ChangeLine.Writing("add", text, Fill(isFilled), comments),
            isDeclared,
            member.Name
        );
    }

    // A default does not fill the rows here: it is of the column only from this stage on.
    private void Finish(MemberShape member, ConstraintChanges constraints)
    {
        var needsFill = !member.IsNullable;

        if (member.IsNullable && member.Default is null)
        {
            return;
        }

        var text = DeclarationText.Member(Target.Model, member.Name);
        _changes.Complete(ChangeLine.Writing("alter", text), needsFill);

        // Restating a reference takes its 'unique' away, which is an annotation of the entity.
        if (member.IsReference)
        {
            foreach (
                var constraint in constraints.Added.Where(x => x.RestatingMember == member.Name)
            )
            {
                _changes.Complete(
                    new ChangeLine(
                        $"add {DeclarationText.OfEntity(constraint.Declaration!, constraint.Members)}"
                    ),
                    needsFill
                );
            }
        }
    }

    // A name gone and a name added of one type may be a rename, which only a person writes.
    private List<string> Suggestions(MemberShape member, IReadOnlyList<MemberShape> gone) =>
        [
            .. gone.Where(x =>
                    x.Type == member.Type
                    && x.IsReference == member.IsReference
                    && x.IsNullable == member.IsNullable
                )
                .Take(1)
                .SelectMany(x =>
                    new[]
                    {
                        $"Is `{member.Name}` the old `{x.Name}`? Then write this instead of the `add` and the `keep`:",
                        $"rename {x.Name} to {member.Name}",
                    }
                        .Concat(TakenAlong(x.Name, member.Name))
                        .Concat(SqlComments())
                ),
        ];

    // What is over the member and has a name of its own — or an unnamed index whose derived name meets a new index
    // after the rename — is taken by the rename, as it was: a line of the block that says it would make it twice
    // (ORM032). What changes in it is left for the next 'create', in whatever way it changes.
    private IReadOnlyList<string> TakenAlong(string from, string to)
    {
        var constraints = Source
            .Constraints.Where(x =>
                x.Declaration is { SqlName: not null, Sql: null } && x.NamedMembers.Contains(from)
            )
            .Select(x => x.DatabaseName);

        var indexes = Source
            .Indexes.Where(x =>
                x.Declaration is { SqlName: not null, Sql: null }
                && x.Declaration.NamedMembers.Contains(from)
            )
            .Select(x => x.DatabaseName);

        var declared = Target
            .Constraints.Select(x => x.DatabaseName)
            .Concat(Target.Indexes.Select(x => x.DatabaseName))
            .ToHashSet();

        var names = constraints
            .Concat(indexes)
            .Where(declared.Contains)
            .Select(GoodbqlText.Quoted)
            .Concat(UnnamedIndexesTakenAlong(from, to))
            .Distinct()
            .ToList();

        return names.Count == 0
            ? []
            :
            [
                $"Leave out each other line that says {string.Join(", ", names)} too: the rename takes it along,",
                "and the next `create` writes what else changes in it.",
            ];
    }

    // An unnamed index over the old member derives a name from the new one when renamed; any new index in the block
    // that derives the same name would collide with it (ORM032).
    private IEnumerable<string> UnnamedIndexesTakenAlong(string from, string to)
    {
        var renamed = Source.Model.Renamed(from, to);

        var carriedNames = Source
            .Model.Indexes.Select((source, i) => (Source: source, Renamed: renamed.Indexes[i]))
            .Where(x =>
                x.Source is { SqlName: null, Sql: null } && x.Source.NamedMembers.Contains(from)
            )
            .Select(x =>
                IndexDefinitions.NameOf(
                    renamed,
                    x.Renamed,
                    Target.Table.Name,
                    Source.Targets,
                    _convention
                )
            )
            .OfType<string>()
            .ToHashSet(SqliteNameComparer.Instance);

        if (carriedNames.Count == 0)
        {
            return [];
        }

        return _pair
            .Difference.NewIndexes.Where(x => carriedNames.Contains(x.DatabaseName))
            .Select(x =>
                x.Declaration.SqlName is { } written
                    ? GoodbqlText.Quoted(written)
                    : $"`{DeclarationText.OfIndex(x.Declaration)}`"
            );
    }

    // A column that changes its name is not followed into SQL, which is not read (061).
    private IReadOnlyList<string> SqlComments()
    {
        var checks = Source
            .Constraints.Where(x => x.Declaration?.Sql is not null)
            .Select(x => new KeptSql(
                KeptSqlKind.Check,
                x.DatabaseName,
                x.Declaration!.Database == DatabaseName.PostgreSql
            ));

        var indexes = Source
            .Indexes.Where(x => x.Declaration.Sql is not null)
            .Select(x => new KeptSql(
                x.Declaration.IsNoOverlap ? KeptSqlKind.NoOverlap : KeptSqlKind.Index,
                x.DatabaseName,
                x.Declaration.IsPostgreSqlOnly
            ));

        var kept = checks.Concat(indexes).ToList();

        if (kept.Count == 0)
        {
            return [];
        }

        var said = kept.GroupBy(x => x.Kind).Select(Named).ToList();

        var verb = said.Count == 1 ? "has" : "have";

        // SQLite holds nothing of what is of PostgreSQL alone.
        var consequence =
            Source.SqliteTable is null || kept.All(x => x.IsPostgreSqlAlone)
                ? ""
                : ", or SQLite refuses to build the table again";

        return
        [
            $"A rename leaves SQL as it is written: {string.Join(" and ", said)} {verb} to say the new name in this "
                + $"migration if it names the column{consequence}.",
        ];
    }

    private static string Named(IGrouping<KeptSqlKind, KeptSql> kept)
    {
        var kind = kept.Key switch
        {
            KeptSqlKind.Check => "check",
            KeptSqlKind.NoOverlap => $"'postgres::{AnnotationCatalog.NoOverlap}'",
            _ => "index",
        };

        var names = string.Join(", ", kept.Select(x => $"\"{x.Name}\"").Distinct());

        return $"the {kind} {names}";
    }

    private void Keep(MemberShape member)
    {
        var line = member.IsAllShared
            ? new ChangeLine(
                $"drop {member.Name}",
                [
                    $"Every part of '{member.Name}' is shared, so only its foreign key goes; the columns stay.",
                ]
            )
            : new ChangeLine(
                $"keep {member.Name}",
                member.IsReference
                    ?
                    [
                        member.Parts.Count == 0
                            ? $"The foreign key of \"{member.Column}\" goes; the column and its data stay."
                            : $"The foreign key of {Quoted(member.Columns)} goes; the columns and their data stay.",
                    ]
                    : null,
                $"drop {member.Name}"
            );

        if (_policies.Holds(member.Name))
        {
            var held = new ChangeLine(
                string.Empty,
                [
                    $"'{member.Name}' is read by a policy that stays, so it stays too. Once the policy is removed:",
                    line.Code,
                ]
            );

            var place = PlaceOfKeeping(member);

            _changes.Keep(
                place == RemovalPlace.AheadOfExternals ? place : RemovalPlace.OwnBlock,
                held,
                isDeclared: false
            );
        }
        else
        {
            var isDeclared = _declared.Has(member.Name);
            _changes.Keep(PlaceOfKeeping(member), line, isDeclared);
        }
    }

    private void Constrain(
        ConstraintChanges constraints,
        IReadOnlyList<string> late,
        IReadOnlyList<MemberShape> staged,
        IReadOnlyList<MemberShape> written,
        bool isKeyOfOneThatLeaves
    )
    {
        var losesOwnKey = constraints.Removed.Any(x => x.Role == ConstraintRole.PrimaryKey);

        foreach (var constraint in constraints.Removed)
        {
            // What a 'declare' adds under this name would go with it, were it removed afterwards.
            var isDeclared =
                _declared.Touches(constraint)
                || constraints.Added.Any(x =>
                    x.DatabaseName == constraint.DatabaseName && _declared.Touches(x)
                );

            var place = PlaceOf(
                constraint,
                constraints,
                isDeclared,
                losesOwnKey,
                isKeyOfOneThatLeaves
            );

            var name = NameAt(place, constraint.DatabaseName, constraints.NameOf(constraint));

            _changes.Remove(
                place,
                new ChangeLine($"remove {constraints.RemovalOf(constraint, name)}"),
                isDeclared
            );
        }

        foreach (var constraint in constraints.Added)
        {
            var line = new ChangeLine(
                $"add {DeclarationText.OfEntity(constraint.Declaration!, constraint.Members)}",
                CanFail(constraint) ? [MayFail] : null
            );

            if (constraint.NamedMembers.Any(late.Contains))
            {
                _changes.Complete(line, needsFill: false);
            }
            else
            {
                _changes.Add(
                    BlockPosition.Constraint,
                    line,
                    _declared.Touches(constraint) && !NamesComputed(constraint.NamedMembers)
                );
            }
        }

        foreach (var member in written)
        {
            var isNewRule = Target
                .ConstraintsOf(member.Name)
                .Where(x => ConstraintChanges.IsRestated(x, Target, member.Name))
                .Any(CanFail);

            if (isNewRule && !_declared.Has(member.Name) && !staged.Contains(member))
            {
                _changes.Warn(member.Name, MayFail);
            }
        }
    }

    private RemovalPlace PlaceOf(
        ComparedConstraint constraint,
        ConstraintChanges constraints,
        bool isDeclared,
        bool losesOwnKey,
        bool isKeyOfOneThatLeaves
    )
    {
        var place = constraints.IsRemovedByName(constraint)
            ? _places.Of(
                x => [constraints.NameWith(constraint, x)],
                isDeclared,
                isSql: constraint.Declaration?.Sql is not null,
                losesOwnKey
            )
            : RemovalPlace.OwnBlock;

        // A reference that leaves the key early takes the key with it.
        return
            place == RemovalPlace.OwnBlock
            && constraint.Role == ConstraintRole.PrimaryKey
            && isKeyOfOneThatLeaves
            ? RemovalPlace.WithOwnKey
            : place;
    }

    private RemovalPlace PlaceOfKeeping(MemberShape member) =>
        _places.OfKeeping(
            member,
            _declared.Has(member.Name),
            losesTarget: member.IsReference && !IsOfTheProject(Source.TargetOf(member))
        );

    private bool IsOfTheProject(QualifiedEntityName entity) =>
        _project.Entity(entity.Module, entity.Entity) is not null;

    private void Index(IReadOnlyList<string> gone, IReadOnlyList<string> late)
    {
        // What a 'declare' adds under a name would go with it, were it removed afterwards.
        var declaredNames = _pair
            .Difference.NewIndexes.Where(x => x.Declaration.NamedMembers.Any(_declared.Has))
            .Select(x => x.DatabaseName)
            .ToHashSet(SqliteNameComparer.Instance);

        foreach (var index in _pair.Difference.GoneIndexes.Where(x => !GoesWithAMember(x, gone)))
        {
            RemoveIndex(index, declaredNames);
        }

        foreach (var index in _pair.Difference.NewIndexes)
        {
            AddIndex(index, late);
        }
    }

    // One over a member that goes is gone with it. A rule of periods is removed by name (108): PostgreSQL drops it without a
    // word with a column of 'per:', and refuses to drop one of the period.
    private static bool GoesWithAMember(ComparedIndex index, IReadOnlyList<string> gone) =>
        !index.Declaration.IsNoOverlap
        && index.Declarations.All(x => x.NamedMembers.Any(gone.Contains));

    private void RemoveIndex(ComparedIndex index, HashSet<string> declaredNames)
    {
        var isDeclared =
            index.Declarations.SelectMany(x => x.NamedMembers).Any(_declared.Has)
            || declaredNames.Contains(index.DatabaseName);

        // PostgreSQL gives no other type to a column of a period, so the rule is gone when the SQL of a 'declare' runs, and
        // comes back after it (108).
        if (isDeclared && index.Declaration.IsNoOverlap && !_pair.IsRestored)
        {
            RemoveIndex(
                index,
                RemovalPlace.AheadOfExternals,
                index.DatabaseName,
                isDeclared: false
            );

            return;
        }

        var place = _places.Of(
            x => index.Declarations.Select(y => NameWith(y, x)),
            isDeclared,
            isSql: index.Declarations.Any(x => x.Sql is not null),
            mayChangeMeanwhile: index.Declarations.Any(IsNamedByColumnsThatChange)
        );

        RemoveIndex(index, place, NameAt(place, index.DatabaseName, NameOf(index)), isDeclared);
    }

    private void RemoveIndex(
        ComparedIndex index,
        RemovalPlace place,
        string name,
        bool isDeclared
    ) =>
        _changes.Remove(
            place,
            new ChangeLine($"remove {DeclarationText.OfIndexNamed(index.Declaration, name)}"),
            isDeclared
        );

    private void AddIndex(ComparedIndex index, IReadOnlyList<string> late)
    {
        var line = new ChangeLine(
            $"add {DeclarationText.OfIndex(index.Declaration)}",
            RowsMayRefuse(index) ? [MayFail] : null
        );

        if (index.Declaration.NamedMembers.Any(late.Contains))
        {
            _changes.Complete(line, needsFill: false);

            return;
        }

        _changes.Add(
            BlockPosition.Constraint,
            line,
            isDeclared: !index.Declaration.IsNoOverlap
                && index.Declaration.NamedMembers.Any(_declared.Has)
                && !NamesComputed(index.Declaration.NamedMembers)
        );
    }

    private bool RowsMayRefuse(ComparedIndex index)
    {
        if (Source.Indexes.Any(index.SaysTheSameAs))
        {
            return false;
        }

        if (index.Declaration.IsNoOverlap)
        {
            return MayOverlap(index.Declaration);
        }

        // A null may repeat another one, and so may what a function gives for it (101).
        return index.Declaration.IsUnique
            && (
                !index.Declaration.HoldsNullsApart || index.Declaration.NamedMembers.Any(HasValues)
            );
    }

    // A row without a start is in no such rule, and one without what 'per:' names overlaps with none (108).
    private bool MayOverlap(IndexModel index) =>
        HasValues(index.Start.Name) && index.Per.All(x => HasValues(x.Name));

    // A derived name is made of the columns of the key. Once a key that they follow has changed, or lost a part that the
    // index names, in whichever block, the index may be known by another one.
    // Declarations of one index may follow different columns, and then have one name only until the key changes.
    private bool IsNamedByColumnsThatChange(IndexModel index) =>
        index.SqlName is null
        && index
            .Members.SelectMany(x => x.ReadNames)
            .Any(x =>
                Source.ColumnsByName.TryGetValue(x, out var before)
                && !(
                    Target.ColumnsByName.TryGetValue(x, out var after)
                    && before.SequenceEqual(after)
                )
            );

    // The table is renamed after what is removed ahead of the external entities, and before every other block of it.
    private static string NameAt(RemovalPlace place, string before, string afterRename) =>
        place == RemovalPlace.AheadOfExternals ? before : afterRename;

    // A derived name follows the table, which is renamed before the block.
    private string NameOf(ComparedIndex index) =>
        index.Declaration.SqlName is not null || Source.HasTableOf(Target)
            ? index.DatabaseName
            : NameWith(index.Declaration, Source.Targets) ?? index.DatabaseName;

    // The same of one declaration, where the references of the entity reach those targets.
    private string? NameWith(IndexModel index, ReferenceTargets targets) =>
        IndexDefinitions.NameOf(Source.Model, index, Target.Table.Name, targets, _convention);

    // What the table held rows to already, under any name, and what is looser than it, cannot fail.
    private bool CanFail(ComparedConstraint constraint) =>
        constraint.Role != ConstraintRole.PrimaryKey
        && !Source.Constraints.Any(constraint.SaysTheSameAs)
        && !Source.Constraints.Any(x => ConstraintLooseness.Loosens(x, constraint))
        // SQL says nothing of the members that it reads (061), so any row may be refused.
        && (constraint.Declaration?.Sql is not null || constraint.Members.Any(HasValues));

    // A column that is new, optional and without a default holds no value that a rule could refuse.
    private bool HasValues(string member) =>
        Source.Member(member) is not null
        || _pair.KeptColumn(member) is not null
        || Target.Member(member)
            is { IsNullable: false }
                or { Default: not null }
                or { IsComputed: true };

    // The column of a collection of values keeps its default when it is kept, so no row is without a value (037).
    private static bool HasEmptyForMissing(MemberShape member) =>
        ValueCollectionType.Of(member.Type) is not null;

    private static string Quoted(IEnumerable<string> columns) =>
        string.Join(", ", columns.Select(x => $"\"{x}\""));

    private static string Fill(bool isFilled) => isFilled ? " = todo" : string.Empty;

    private enum KeptSqlKind
    {
        Check,
        Index,
        NoOverlap,
    }

    private static ChangeLine Dropping(string member) => new($"drop {member}");

    private readonly record struct KeptSql(KeptSqlKind Kind, string Name, bool IsPostgreSqlAlone);
}
