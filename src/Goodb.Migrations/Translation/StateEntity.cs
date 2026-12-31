using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation;

/// <summary>An entity of a replayed state, live or kept, or the table of a collection of one.</summary>
internal sealed record StateEntity(
    int Id,
    string Module,
    string Schema,
    EntityModel Model,
    IReadOnlyList<KeptColumn>? KeptReferences
)
{
    /// <summary>For the table of a collection, the entity that has it (048).</summary>
    public int? OwnerId { get; init; }

    public bool IsKept => KeptReferences is not null;

    /// <summary>The references of a kept entity that share every part (086).</summary>
    public IReadOnlyDictionary<string, SharedReferenceKept> KeptShared { get; init; } =
        new Dictionary<string, SharedReferenceKept>();

    public QualifiedEntityName Name => QualifiedEntityName.From(Module, Model.Name);

    /// <summary>The session values of its module (041), which its policy and defaults read.</summary>
    public EquatableArray<SessionValueModel> Sessions { get; init; } = new([]);

    /// <summary>The functions that its defaults call (066, 072).</summary>
    public required DeclaredFunctions Functions { get; init; }

    /// <summary>Every entity of a state, those that it keeps last, each followed by the tables of its collections.</summary>
    public static IEnumerable<StateEntity> AllOf(SchemaState state, NamingConvention convention)
    {
        var ids = state.Identities.ToDictionary(x => (x.Module, x.Entity), x => x.Id);

        foreach (var module in state.Modules)
        {
            var schema = EntityTables.SchemaOf(module, convention);

            var functions = new DeclaredFunctions(module.ModuleName, state.Function);

            foreach (var entity in module.Entities.Where(x => !x.IsTemplate))
            {
                var placed = Placed(entity, module.ModuleName, module.ModuleSchema);

                yield return new StateEntity(
                    ids[(module.ModuleName, entity.Name)],
                    module.ModuleName,
                    schema,
                    placed,
                    KeptReferences: null
                )
                {
                    Sessions = module.Sessions,
                    Functions = functions,
                };

                foreach (
                    var table in CollectionTablesOf(
                        ids[(module.ModuleName, entity.Name)],
                        module.ModuleName,
                        schema,
                        placed,
                        functions
                    )
                )
                {
                    yield return table;
                }
            }
        }

        foreach (var kept in state.Entities)
        {
            var written =
                state.Modules.FirstOrDefault(x => x.ModuleName == kept.Module)?.ModuleSchema
                ?? state.KeptModules.FirstOrDefault(x => x.Name == kept.Module)?.Schema;

            var schema = EntityTables.SchemaOf(kept.Module, written, convention);
            var placed = Placed(kept.Entity, kept.Module, written);
            var functions = new DeclaredFunctions(kept.Module, state.Function);

            yield return new StateEntity(kept.Id, kept.Module, schema, placed, kept.References)
            {
                KeptShared = kept.Shared,
                Sessions =
                    state.Modules.FirstOrDefault(x => x.ModuleName == kept.Module)?.Sessions
                    ?? state.KeptModules.FirstOrDefault(x => x.Name == kept.Module)?.Sessions
                    ?? new([]),
                Functions = functions,
            };

            // What a kept entity has in tables of its own stays as it is.
            foreach (
                var table in CollectionTablesOf(kept.Id, kept.Module, schema, placed, functions)
            )
            {
                yield return table;
            }
        }
    }

    // The model with where it is, and each target with the module that its name is written of.
    private static EntityModel Placed(EntityModel model, string module, string? schema) =>
        model with
        {
            Module = module,
            ModuleSchema = schema,
            References = new EquatableArray<ReferenceModel>([
                .. model.References.Select(x =>
                {
                    var written = QualifiedTypeName.Parse(x.TargetEntity);

                    return x with
                    {
                        TargetEntity = written.Name,
                        TargetModule = written.Module ?? x.TargetModule ?? module,
                    };
                }),
            ]),
        };

    private static IEnumerable<StateEntity> CollectionTablesOf(
        int ownerId,
        string module,
        string schema,
        EntityModel owner,
        DeclaredFunctions functions
    ) =>
        owner.Collections.Select(x => new StateEntity(
            x.Serial,
            module,
            schema,
            CollectionTables.Of(owner, x),
            KeptReferences: null
        )
        {
            OwnerId = ownerId,
            Functions = functions,
        });
}
