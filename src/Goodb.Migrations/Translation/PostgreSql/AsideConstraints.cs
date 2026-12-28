using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>Constraint names temporarily moved aside before table moves in one migration unit.</summary>
internal sealed class AsideConstraints(IReadOnlyDictionary<string, string> renamed)
{
    public static readonly AsideConstraints Empty = new(new Dictionary<string, string>());

    public bool IsEmpty => renamed.Count == 0;

    public bool Contains(string original) => renamed.ContainsKey(original);

    public string AsideOf(string original) => renamed[original];

    public bool TryGetAside(string original, out string aside) =>
        renamed.TryGetValue(original, out aside!);

    /// <summary>Whether <paramref name="constraint"/> holds the aside name of <paramref name="original"/>.</summary>
    public bool Matches(ConstraintDef constraint, string original) =>
        renamed.Any(x =>
            ConstraintNames.AsStored(x.Key) == ConstraintNames.AsStored(original)
            && ConstraintNames.AsStored(constraint.Name) == ConstraintNames.AsStored(x.Value)
        );
}
