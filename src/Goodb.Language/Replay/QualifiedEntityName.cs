using System;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Replay;

/// <summary>The name of an entity with that of its module, as <c>module.Name</c>.</summary>
internal readonly record struct QualifiedEntityName
{
    private QualifiedEntityName(string module, string entity)
    {
        Module = module;
        Entity = entity;
    }

    public string Module { get; }

    public string Entity { get; }

    public static QualifiedEntityName From(string module, string entity) =>
        string.IsNullOrWhiteSpace(module) || string.IsNullOrWhiteSpace(entity)
            ? throw new ArgumentException($"'{module}.{entity}' is not a name of an entity.")
            : new QualifiedEntityName(module, entity);

    /// <summary>Reads what <see cref="ToString"/> writes; no name has a dot.</summary>
    public static QualifiedEntityName Parse(string written)
    {
        var dot = written.IndexOf('.');

        return From(written.Substring(0, dot), written.Substring(dot + 1));
    }

    /// <summary>What a name written in <paramref name="module"/> means: <c>Name</c>, or <c>module.Name</c> (049).</summary>
    public static QualifiedEntityName Meant(string module, string written)
    {
        var name = QualifiedTypeName.Parse(written);

        return From(name.Module ?? module, name.Name);
    }

    public static implicit operator string(QualifiedEntityName self) => self.ToString();

    public override string ToString() => $"{Module}.{Entity}";
}
