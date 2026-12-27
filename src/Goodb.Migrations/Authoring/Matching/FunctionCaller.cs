using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Matching;

/// <summary>What calls a function in its default: a member of an entity, or a column that stays of one (072).</summary>
internal readonly record struct FunctionCaller(
    QualifiedEntityName Entity,
    string Member,
    bool IsKeptColumn
);
