using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>What <c>create</c> leaves for later, each with what a person has to write first.</summary>
internal sealed class Blockage
{
    private readonly Dictionary<QualifiedEntityName, List<string>> _entities = [];
    private readonly Dictionary<string, List<string>> _modules = [];
    private readonly HashSet<string> _unmovedModules = [];
    private readonly HashSet<string> _once = [];

    /// <summary>The comments of each blocked entity.</summary>
    public IReadOnlyDictionary<QualifiedEntityName, List<string>> Entities => _entities;

    /// <summary>The comments of each module that waits without an entity to say it at.</summary>
    public IReadOnlyDictionary<string, List<string>> Modules => _modules;

    /// <summary>The modules whose database schema is not changed yet.</summary>
    public IReadOnlySet<string> UnmovedModules => _unmovedModules;

    public bool Holds(QualifiedEntityName entity) => _entities.ContainsKey(entity);

    /// <summary>The entities of both sides whose changes are written now, member by member.</summary>
    public IEnumerable<EntityPair> WritableOf(SchemaMatch match) =>
        match.Pairs.Where(x => !Holds(x.QualifiedName) && !x.IsDeclaredWhole);

    public void Block(QualifiedEntityName entity, string comment) =>
        Add(_entities, entity, comment);

    /// <summary>
    /// The same with a statement that works once in a file: it is written at the first entity alone that asks for it.
    /// </summary>
    public void BlockOnce(QualifiedEntityName entity, string statement)
    {
        _once.Add(statement);
        Block(entity, statement);
    }

    /// <summary>Whether the comment is a statement that a file has once.</summary>
    public bool IsOnce(string comment) => _once.Contains(comment);

    public void LeaveInPlace(string module) => _unmovedModules.Add(module);

    public void BlockModule(string module, string comment) => Add(_modules, module, comment);

    private static void Add<TKey>(Dictionary<TKey, List<string>> reasons, TKey key, string comment)
        where TKey : notnull
    {
        if (!reasons.TryGetValue(key, out var comments))
        {
            comments = [];
            reasons[key] = comments;
        }

        if (!comments.Contains(comment))
        {
            comments.Add(comment);
        }
    }
}
