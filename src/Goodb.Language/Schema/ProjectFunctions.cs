using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The functions of the database that the modules of a project declare (042).</summary>
internal sealed class ProjectFunctions
{
    private readonly Dictionary<(string Module, string Name), DatabaseFunction> _declared = new();

    // A dictionary promises no order, and what is made of 'Of' is compared by its order.
    private readonly List<(string Module, DatabaseFunction Function)> _inOrder = new();

    public ProjectFunctions(IEnumerable<SchemaModel> schemas)
    {
        // The second declaration of a name is reported (ORM371) and reaches no call.
        foreach (var schema in InOrder(schemas))
        {
            foreach (var function in schema.Functions)
            {
                var key = (schema.ModuleName, function.Name);

                if (!_declared.ContainsKey(key))
                {
                    _declared[key] = function;
                    _inOrder.Add((schema.ModuleName, function));
                }
            }
        }
    }

    /// <summary>The files in the order by which a declaration of a name is the first one.</summary>
    public static IEnumerable<SchemaModel> InOrder(IEnumerable<SchemaModel> schemas) =>
        schemas.OrderBy(x => x.FilePath, System.StringComparer.Ordinal);

    /// <summary>The functions that the other modules declare, each with its module.</summary>
    public IEnumerable<(string Module, DatabaseFunction Function)> OutsideOf(string module) =>
        _declared.Where(x => x.Key.Module != module).Select(x => (x.Key.Module, x.Value));

    /// <summary>The functions that the module declares.</summary>
    public IEnumerable<DatabaseFunction> OfModule(string module) =>
        _declared.Where(x => x.Key.Module == module).Select(x => x.Value);

    /// <summary>The function that the module declares by the name, if any.</summary>
    public DatabaseFunction? Find(string module, string name) =>
        _declared.TryGetValue((module, name), out var function) ? function : null;

    /// <summary>The functions of the module, in the order in which each was first declared.</summary>
    public IReadOnlyList<DatabaseFunction> Of(string module) =>
        [.. _inOrder.Where(x => x.Module == module).Select(x => x.Function)];

    /// <summary>The modules that declare a function of the name, in order.</summary>
    public IReadOnlyList<string> ModulesDeclaring(string name) =>
        [
            .. _declared
                .Keys.Where(x => x.Name == name)
                .Select(x => x.Module)
                .OrderBy(x => x, System.StringComparer.Ordinal),
        ];
}
