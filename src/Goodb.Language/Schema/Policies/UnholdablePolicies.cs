using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>
/// A <c>policy</c> that every database has to hold, in a project of SQLite alone, which holds none (095). It is a rule of
/// the sources and not of the migrations, which are not written again once they were applied: SQLite refuses the
/// migration that brings such a policy, or the units over a table that was adopted with it.
/// </summary>
internal static class UnholdablePolicies
{
    /// <summary>What is wrong with the policies that the file writes; one is told in no file that inherits it.</summary>
    public static IEnumerable<DiagnosticInfo> Problems(SchemaModel file, TargetDatabase database) =>
        database.IsSqliteAlone()
            ? InheritedProblems.ToldOnce(file.Entities, x => WrittenIn(file.FilePath, x))
            : [];

    private static IEnumerable<DiagnosticInfo> WrittenIn(string filePath, EntityModel entity) =>
        entity
            .Policies.Where(x => x.HoldsEverywhere && x.Location.FilePath == filePath)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.PolicyThatSqliteCannotHold,
                x.Location,
                new EquatableArray<string>([entity.Name])
            ));
}
