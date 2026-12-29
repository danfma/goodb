using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// <c>alter</c> and <c>rename</c> of a collection with a table of its own (048). The table stays the one it was through
/// both, so its rows do: what would leave them without a meaning is refused.
/// </summary>
internal sealed class TableCollectionAlteration
{
    private readonly ReplayedMigration _migration;
    private readonly ReplayedEntity _entity;

    public TableCollectionAlteration(ReplayedMigration migration, ReplayedEntity entity)
    {
        _migration = migration;
        _entity = entity;
    }

    private EntityModel Model => _entity.Model;

    public bool Alter(AlterMember change)
    {
        var (name, location) = (change.Member.Name, change.Location);
        var before = Model.Collections.FirstOrDefault(x => x.Name == name);

        if (
            before is null
            || change.Member.Parsed is not TableCollectionMember { Collection: var after }
        )
        {
            return Refuse(
                location,
                $"{_entity.Name}.{name} does not go between a column and a table of its own: its values would "
                    + "be lost. Add the member under another name, move the rows with 'sql', drop this one and rename."
            );
        }

        if (ProblemOf(before, after, _migration.IsDeclared) is { } problem)
        {
            return Refuse(location, $"{_entity.Name}.{name} {problem}");
        }

        Replace(
            Model.With(new TableCollectionMember(after with { Serial = before.Serial })),
            location
        );

        return true;
    }

    public bool Rename(RenameMember change)
    {
        var (from, to, location) = (change.From.Name, change.To.Name, change.Location);

        if (Model.Has(to) || _migration.Database.Column(_entity, to) is not null)
        {
            return Refuse(location, $"{_entity.Name} already has '{to}'.");
        }

        Replace(
            Model with
            {
                Collections = new EquatableArray<TableCollectionModel>([
                    .. Model.Collections.Select(x => x.Name == from ? x with { Name = to } : x),
                ]),
            },
            location
        );

        _entity.Traces[from] = _migration.Trace(location, "renamed");
        _entity.Traces[to] = _migration.Trace(location, "named");

        return true;
    }

    /// <summary>
    /// What the rows of the table could not be after the change, or null. In a 'declare' the person moved them.
    /// </summary>
    public static string? ProblemOf(
        TableCollectionModel before,
        TableCollectionModel after,
        bool isDeclared
    )
    {
        if (before.Kind != after.Kind)
        {
            return $"is a {before.Kind}, whose rows are told apart as those of a {after.Kind} are not; drop it "
                + "and add it, or move the rows by hand.";
        }

        if (before.Record is null != after.Record is null)
        {
            return "does not go between values and a 'record'; drop it and add it, or move the rows by hand.";
        }

        if (isDeclared)
        {
            return null;
        }

        if (
            before.KeyType is { } key
            && after.KeyType is { } written
            && !TypeWidening.Allows(key, written)
        )
        {
            return $"does not widen its key from {key} to {written}; write it with 'declare'.";
        }

        return before.Record is { } element
            ? ProblemOfMembers(element, after.Record!)
            : ProblemOfType("values", before.Element, after.Element);
    }

    // A member that goes takes its column, which is told where the drops are.
    private static string? ProblemOfMembers(RecordModel before, RecordModel after) =>
        after
            .Members.Select(member =>
                before.Members.FirstOrDefault(x => x.Name == member.Name) is not { } old
                    ? member.IsNullable
                        ? null
                        : $"takes '{member.Name}', which the rows that exist have no value for; make it optional, "
                            + "or write it with 'declare'."
                    : old.IsNullable && !member.IsNullable
                        ? $"requires '{member.Name}', which rows may hold no value in; write it with 'declare'."
                        : ProblemOfColumn(old, member)
            )
            .FirstOrDefault(x => x is not null);

    // The column of a member is held to what that of an entity is (044, 079): one that may refuse or lose a value is
    // written by hand.
    private static string? ProblemOfColumn(PropertyModel before, PropertyModel after)
    {
        var type = ProblemOfType($"'{after.Name}'", before.DslType, after.DslType);

        if (type is not null)
        {
            return type;
        }

        return
            ColumnTypeChange.Allows(after.DslType, before.ColumnType, after.ColumnType)
            && TypeSize.Holds(after.Size, before.Size)
            ? null
            : $"does not hold every value of '{after.Name}' once it goes from {Written(before)} to "
                + $"{Written(after)}; write it with 'declare'.";
    }

    private static string Written(PropertyModel member) =>
        member.ColumnType is { IsOfSize: false } column
            ? $"{member.DslType}{member.Size} {column.Annotation}"
            : $"{member.DslType}{member.Size}";

    private static string? ProblemOfType(string what, string from, string to) =>
        TypeWidening.Allows(from, to)
            ? null
            : $"does not widen its {what} from {from} to {to}; write it with 'declare'.";

    private bool Refuse(LocationInfo location, string problem)
    {
        _migration.Refuse(location, problem);

        return false;
    }

    private void Replace(EntityModel model, LocationInfo location) =>
        _migration.Database.Replace(_entity, model, _migration.Database.Touch(location));
}
