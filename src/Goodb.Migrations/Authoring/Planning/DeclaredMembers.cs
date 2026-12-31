using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>The members of an entity whose changes only <c>declare</c> can say.</summary>
internal sealed record DeclaredMembers(IReadOnlySet<string> Members)
{
    public bool Has(string member) => Members.Contains(member);

    public bool Touches(ComparedConstraint constraint) =>
        constraint.Role == ConstraintRole.PrimaryKey && Members.Count > 0
        // The name of a shared part is of the reference, though its column is of another member (040).
        || constraint.Members.Concat(constraint.NamedMembers).Any(Has);
}
