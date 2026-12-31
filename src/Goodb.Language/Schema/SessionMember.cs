using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// A member called <c>session</c> (105): its own entity names no part of it in its rules, where <c>session.x</c> is a value of
/// the session.
/// </summary>
internal static class SessionMember
{
    public static string Problem(string entity, string part) =>
        $"'{SessionExpression.Prefix}{part}' would be of the session and of the member '{SessionExpression.Library}' of '{entity}'; "
        + $"rename the member, and keep its column with '@column(\"…\")'";

    /// <summary>What a key or an index of the entity names of it; a condition is told of where it is read.</summary>
    public static IEnumerable<DiagnosticInfo> Problems(EntityModel entity) =>
        entity
            .Constraints.SelectMany(x => x.Targets.Select(y => (Name: y, x.Location)))
            .Concat(
                entity.Indexes.SelectMany(x =>
                    x.Members.Concat(x.Include)
                        .Where(y => y.IsPart)
                        .Select(y => (y.Name, y.Location))
                )
            )
            .Where(x => PartName.PartOf(x.Name) is not null)
            .Where(x => PartName.MemberOf(x.Name) == SessionExpression.Library)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.InvalidOperand,
                x.Location,
                new EquatableArray<string>([Problem(entity.Name, PartName.PartOf(x.Name)!)])
            ));
}
