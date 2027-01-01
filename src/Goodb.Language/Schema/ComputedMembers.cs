using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The members that the extensions of a project compute of the values of its types (106).</summary>
internal sealed class ComputedMembers
{
    // By the type or the scalar whose values have them.
    private readonly Dictionary<(string Type, string Name), FunctionInModule> _byType = new();

    private readonly ILookup<string, FunctionInModule> _byName;

    /// <param name="declared">All that the modules write, of which those that are no member are left out.</param>
    public ComputedMembers(IEnumerable<FunctionInModule> declared)
    {
        foreach (var member in declared)
        {
            if (member.Function.Extends is { } type)
            {
                _byType[(type.Name, member.Function.MemberName)] = member;
            }
        }

        _byName = _byType.ToLookup(x => x.Key.Name, x => x.Value, System.StringComparer.Ordinal);
    }

    public bool IsEmpty => _byType.Count == 0;

    /// <summary>Whether a value of some type has a member of the name.</summary>
    public bool HasOneNamed(string name) => _byName.Contains(name);

    /// <summary>The members of the name, of whatever type.</summary>
    public IEnumerable<FunctionInModule> Named(string name) => _byName[name];

    /// <summary>The members of the values of a type, and of a scalar over it, which has both.</summary>
    /// <param name="type">The type of the value.</param>
    /// <param name="scalar">Its scalar, or null.</param>
    public IEnumerable<FunctionInModule> Of(GoodbType type, string? scalar) =>
        _byType
            .Where(x => x.Key.Type == type.Name || x.Key.Type == NameOf(scalar))
            .Select(x => x.Value);

    /// <summary>The member that a value has by the name, if any.</summary>
    /// <param name="type">The type of the value.</param>
    /// <param name="scalar">Its scalar, whose members it has beside those of the type; or null.</param>
    /// <param name="name">The member.</param>
    public FunctionInModule? Find(GoodbType type, string? scalar, string name) =>
        NameOf(scalar) is { } own && _byType.TryGetValue((own, name), out var ofScalar) ? ofScalar
        : _byType.TryGetValue((type.Name, name), out var ofType) ? ofType
        : null;

    // A scalar of another module may be named with it.
    private static string? NameOf(string? scalar) =>
        scalar is null ? null : QualifiedTypeName.Parse(scalar).Name;
}
