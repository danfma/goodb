using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// A change of case in a <c>check</c> (124) that SQLite holds too: it changes the letters of ASCII alone there, as it does
/// in a query.
/// </summary>
internal static class CheckCaseWarnings
{
    /// <summary>
    /// Each call once, where it is written. The files of a project are asked together, as one may use the scalar or the
    /// entity that another declares, and has its check then.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        IEnumerable<SchemaModel> schemas,
        TargetDatabase database
    ) =>
        schemas
            .Where(x => x.IsValid)
            .SelectMany(x => x.Entities)
            .SelectMany(x => x.Properties.SelectMany(y => y.Constraints).Concat(x.Constraints))
            .Where(x => x.Check is not null && x.Database != DatabaseName.PostgreSql)
            .SelectMany(x => x.Check!.DescendantsAndSelf().OfType<FunctionExpression>())
            .Where(x =>
                !x.IsOfTheDatabase && LanguageFunctions.Find(x.Name) is { ChangesCase: true }
            )
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.AsciiOnlyCase,
                x.Location,
                new EquatableArray<string>([x.Written])
            ))
            .Where(x => x.IsToldFor(database))
            // Each member of a scalar, and each entity that inherits the check, has it again, in any file.
            .Distinct();
}
