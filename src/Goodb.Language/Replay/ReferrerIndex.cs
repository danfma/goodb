using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// Who has a reference to a name of a module, so that a change there is followed without reading every entity.
/// </summary>
internal sealed class ReferrerIndex
{
    private readonly Dictionary<
        (ReplayedModule Module, string Target),
        HashSet<ReplayedEntity>
    > _referrers = [];

    /// <summary>Takes the references that the entity has now; before they change, <see cref="Remove"/> it.</summary>
    public void Add(ReplayedEntity entity)
    {
        foreach (var reference in entity.Model.References)
        {
            var key = (entity.Module, reference.TargetEntity);

            if (!_referrers.TryGetValue(key, out var found))
            {
                found = [];
                _referrers.Add(key, found);
            }

            found.Add(entity);
        }
    }

    public void Remove(ReplayedEntity entity)
    {
        foreach (var reference in entity.Model.References)
        {
            if (_referrers.TryGetValue((entity.Module, reference.TargetEntity), out var found))
            {
                found.Remove(entity);
            }
        }
    }

    public IReadOnlyList<ReplayedEntity> Of(ReplayedModule module, string name) =>
        _referrers.TryGetValue((module, name), out var found) ? [.. found.OrderBy(x => x.Id)] : [];
}
