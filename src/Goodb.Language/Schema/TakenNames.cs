using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The names that a member declared instead of a reference cannot have: those of C# and of the columns that the
/// entities with that reference use already. The reference itself is replaced, so its names are free.
/// </summary>
internal sealed class TakenNames
{
    private readonly Dictionary<string, string> _csharp = new(System.StringComparer.Ordinal);

    // SQLite takes two names that differ only in the case of ASCII letters for one.
    private readonly Dictionary<string, string> _columns = new(SqliteNameComparer.Instance);

    private readonly NamingConvention _convention;

    private TakenNames(NamingConvention convention) => _convention = convention;

    /// <summary>
    /// The names around <paramref name="reference"/>: of the entity that declares it, and of each that inherits it,
    /// which would inherit what is declared instead too.
    /// </summary>
    public static TakenNames Around(
        ReferenceModel reference,
        IReadOnlyList<EntityModel> entities,
        NamingConvention convention
    )
    {
        var taken = new TakenNames(convention);

        foreach (var entity in entities)
        {
            if (entity.References.Any(x => IsSame(x, reference)))
            {
                taken.Add(entity, reference);
            }
        }

        return taken;
    }

    /// <summary>Why a value member cannot be called <paramref name="name"/>, or null, and then the name is taken.</summary>
    public string? Claim(string name)
    {
        var csharp = Naming.ToPascalCase(name);
        var column = ConstraintNames.AsStored(NamingConventions.Resolve(name, null, _convention));

        if (!GeneratedName.CanNameMember(csharp))
        {
            return "no generated type can have a member of that name";
        }

        if (_csharp.TryGetValue(csharp, out var reason) || _columns.TryGetValue(column, out reason))
        {
            return reason;
        }

        const string Suggested = "another part of the key comes to that name";
        _csharp[csharp] = Suggested;
        _columns[column] = Suggested;

        return null;
    }

    private static bool IsSame(ReferenceModel one, ReferenceModel other) =>
        one.TargetLocation.Equals(other.TargetLocation);

    private void Add(EntityModel entity, ReferenceModel replaced)
    {
        var reason = $"'{entity.Name}' already uses that name";

        // The class of the entity cannot have a member of its own name.
        _csharp[entity.Name] = reason;

        foreach (var property in entity.Properties)
        {
            _csharp[Naming.ToPascalCase(property.Name)] = reason;
            AddColumn(EntityColumns.ValueColumn(property, _convention), reason);
        }

        foreach (var other in entity.References.Where(x => !IsSame(x, replaced)))
        {
            _csharp[Naming.ToPascalCase(other.Name)] = reason;
        }

        foreach (var key in EntityColumns.ToOne(entity).Where(x => !IsSame(x, replaced)))
        {
            _csharp[EntityColumns.ForeignKeyProperty(key)] = reason;
            AddColumn(EntityColumns.ForeignKeyColumn(key, _convention), reason);
        }
    }

    private void AddColumn(string column, string reason) =>
        _columns[ConstraintNames.AsStored(column)] = reason;
}
