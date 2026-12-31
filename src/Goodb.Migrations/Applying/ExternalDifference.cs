using System.Text;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Applying;

/// <summary>What a database has under the name of an entity or a view that something else makes (049, 099).</summary>
internal enum FoundRelation
{
    Table,
    View,
}

/// <summary>Says what a database has otherwise than an external entity or view declares (<c>ORM436</c>), and what to write.</summary>
internal static class ExternalDifference
{
    /// <param name="declared">The table or the view, as it is declared.</param>
    /// <param name="name">What the database calls it.</param>
    /// <param name="found">What the database has.</param>
    /// <returns>The declaration to write in place of the other one, or null when it is of that kind.</returns>
    public static string? OfKind(PhysicalTable declared, string name, FoundRelation found)
    {
        var model = declared.External!;

        return (model.IsView, found) switch
        {
            (true, FoundRelation.Table) =>
                $"{name} is a table; write 'external entity {model.Name}' in place of 'external view {model.Name}'",
            (false, FoundRelation.View) =>
                $"{name} is a view; write 'external view {model.Name}' in place of 'external entity {model.Name}'"
                    + InPlaceOfTheKey(model),
            _ => null,
        };
    }

    /// <summary>That nothing of the name is there.</summary>
    public static string Missing(PhysicalTable declared, string name) =>
        declared.External!.IsView
            ? $"the view {name} is not there"
            : $"table {name}, of the external entity {declared.Declared.Entity}";

    /// <summary>A difference of a column, with what declares it.</summary>
    public static string OfColumn(PhysicalTable declared, string difference) =>
        $"{difference} (external {declared.External!.Noun} {declared.Declared.Entity})";

    // What was read by a key is read by a query that compares its members.
    private static string InPlaceOfTheKey(EntityModel entity)
    {
        var key = EntityColumns.KeyMemberNames(entity);
        var types = key.Select(x => TypeOf(entity, x)).OfType<string>().ToList();

        if (key.Count == 0 || types.Count < key.Count)
        {
            return string.Empty;
        }

        var row = key.Contains("r") ? "row" : "r";

        var name =
            $"{NamingConventions.Resolve(entity.Name, null, NamingConvention.SnakeCase)}_by_{string.Join("_and_", key)}";

        var parameters = string.Join(", ", key.Zip(types, (member, type) => $"{member}: {type}"));
        var compared = string.Join(" && ", key.Select(x => $"{row}.{x} == {x}"));

        return $". A view has no key, so in place of 'GetAsync' write 'query {name}({parameters}) "
            + $"{{ from {row} in {entity.Name} where {compared} select {row} }}'";
    }

    private static string? TypeOf(EntityModel entity, string member) =>
        entity.Properties.FirstOrDefault(x => x.Name == member)?.DslType
        ?? entity.References.FirstOrDefault(x => x.Name == member)?.TargetEntity;
}
