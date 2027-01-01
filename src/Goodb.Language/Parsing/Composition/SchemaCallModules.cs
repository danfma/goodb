using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Composition;

/// <summary>
/// Writes the call of each <c>@default</c> (072) and of each index (101) with the module of its function: the one where
/// the call is written. While members are composed every call names it; an entity that has a table then names another
/// module alone, so that renaming its own module changes nothing of the call.
/// </summary>
internal static class SchemaCallModules
{
    /// <summary>Tells the calls of the functions of the language (105) from those of the module.</summary>
    public static void NameOfLanguage(EntityMembers members, LanguageCalls calls)
    {
        for (var i = 0; i < members.Properties.Count; i++)
        {
            members.Properties[i] = calls.Of(members.Properties[i]);
        }

        for (var i = 0; i < members.Indexes.Count; i++)
        {
            members.Indexes[i] = calls.Of(members.Indexes[i]);
        }
    }

    /// <summary>Names <paramref name="module"/> in each call that names none.</summary>
    public static void Name(EntityMembers members, string module)
    {
        for (var i = 0; i < members.Properties.Count; i++)
        {
            var property = members.Properties[i];

            if (property.Default is { Call: { Library: null, UsesColons: false } } value)
            {
                members.Properties[i] = property with { Default = value.Naming(module) };
            }
        }

        for (var i = 0; i < members.Indexes.Count; i++)
        {
            members.Indexes[i] = members
                .Indexes[i]
                .WithCalls(x =>
                    x is { Library: null, UsesColons: false } ? x with { Library = module } : x
                );
        }
    }

    /// <summary>The value as an entity of <paramref name="module"/> writes it.</summary>
    public static PropertyModel SeenFrom(PropertyModel property, string module) =>
        property switch
        {
            { Default: { } value } => property with { Default = value.SeenFrom(module) },
            { Kept: { } kept } => property with { Kept = kept.WithCalls(x => SeenFrom(x, module)) },
            _ => property,
        };

    /// <summary>The index as an entity of <paramref name="module"/> writes it.</summary>
    public static IndexModel SeenFrom(IndexModel index, string module) =>
        index.WithCalls(x => SeenFrom(x, module));

    /// <summary>The indexes with the calls of the functions of a module that has another name now.</summary>
    /// <param name="indexes">The indexes of an entity.</param>
    /// <param name="old">The name that the module had.</param>
    /// <param name="module">The name that it has.</param>
    /// <param name="owner">The module of the entity.</param>
    public static EquatableArray<IndexModel> Following(
        IEnumerable<IndexModel> indexes,
        string old,
        string module,
        string owner
    ) => new([.. indexes.Select(x => x.WithCalls(y => Following(y, old, module, owner)))]);

    /// <summary>The same of what the database keeps in a column (116).</summary>
    public static IndexComputation Following(
        IndexComputation kept,
        string old,
        string module,
        string owner
    ) => kept.WithCalls(x => Following(x, old, module, owner));

    private static FunctionExpression Following(
        FunctionExpression call,
        string old,
        string module,
        string owner
    ) => call.Library == old ? SeenFrom(call with { Library = module }, owner) : call;

    private static FunctionExpression SeenFrom(FunctionExpression call, string module) =>
        !call.UsesColons && call.Library == module ? call with { Library = null } : call;
}
