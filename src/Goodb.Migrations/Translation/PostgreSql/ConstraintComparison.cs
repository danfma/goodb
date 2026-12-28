using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>The constraints of one table as it was and as it is to be.</summary>
internal static class ConstraintComparison
{
    /// <summary>
    /// Writes the drops and the additions, gives the renames to <paramref name="renames"/>, or says why there is no SQL.
    /// </summary>
    public static string? Write(
        PhysicalTable before,
        PhysicalTable after,
        ColumnComparison columns,
        MemberOrigins origins,
        AsideConstraints aside,
        OrderedChanges changes,
        List<PendingRename> renames
    )
    {
        if (UnwritableChange.OfTheKey(before, after, origins) is { } problem)
        {
            return problem;
        }

        var pairing = DerivedNames.Pair(before.Constraints, after.Constraints, columns.Renames);
        var retyped = columns.Retyped.ToList();

        var again = SqlWrittenAgain.Of(after, origins);

        // A check over a column that changes its type is written again over the new one.
        var rewritten = pairing
            .Pairs.Where(x => Reads(x.After, retyped) || again.Holds(x.Before))
            .ToList();

        var removed = pairing
            .Removed.Concat(rewritten.Select(x => x.Before))
            .Where(x => x.Kind != ConstraintIrKind.PrimaryKey)
            .ToList();

        var added = pairing.Added.Concat(rewritten.Select(x => x.After)).ToList();
        var staying = pairing.Pairs.Except(rewritten).ToList();

        foreach (var (_, name) in origins.RemovedByName.Where(x => x.Entity == after.Id))
        {
            // One that says what another is to say stays: under its name, or renamed to that one's
            // (including one already moved to an aside name before table moves).
            if (staying.Any(x => IsNamed(x.Before, name) || aside.Matches(x.Before, name)))
            {
                continue;
            }

            removed.RemoveAll(x => IsNamed(x, name));

            changes.Add(
                ChangePhase.DroppedConstraints,
                new DropConstraintByName(before.Table, name)
            );
        }

        foreach (var constraint in removed)
        {
            changes.Add(
                ChangePhase.DroppedConstraints,
                new DropConstraint(before.Table, constraint)
            );
        }

        foreach (var constraint in Folded(before, after, columns.Renames))
        {
            changes.Add(
                ChangePhase.DroppedConstraints,
                new DropConstraint(before.Table, constraint, othersRemain: true)
            );
        }

        foreach (var constraint in added)
        {
            changes.Add(ChangePhase.AddedConstraints, new AddConstraint(after.Table, constraint));
        }

        renames.AddRange(
            staying
                .Where(x => x.Before.Name != x.After.Name)
                .Select(x => DerivedNames.RenameOf(after.Table, x))
        );

        return null;
    }

    // The 'unique' constraints that another stood for, and that go while their columns stay unique: a database that an
    // earlier version made may have them.
    private static IEnumerable<ConstraintDef> Folded(
        PhysicalTable before,
        PhysicalTable after,
        IReadOnlyDictionary<string, string> renamed
    )
    {
        var declared = after.Declared.TableConstraints ?? [];

        return (before.Declared.TableConstraints ?? []).Where(x =>
            x.Kind == ConstraintIrKind.Unique
            && !before.Constraints.Any(y => y.Name == x.Name)
            && !declared.Any(y => y.Name == x.Name)
            && after.Constraints.Any(y =>
                y.Kind == ConstraintIrKind.Unique
                && y.Columns.SequenceEqual(x.Columns.Select(c => renamed.GetValueOrDefault(c, c)))
            )
        );
    }

    private static bool Reads(ConstraintDef constraint, IReadOnlyList<string> columns) =>
        constraint.Condition switch
        {
            null => false,
            // SQL is not read (061): one that may name the column is written again.
            SqlCondition sql => columns.Any(sql.Sql.MayName),
            _ => columns.Any(x =>
                PostgreSqlRenderer
                    .Instance.CheckCondition(constraint)
                    .Contains($"\"{x}\"", StringComparison.Ordinal)
            ),
        };

    private static bool IsNamed(ConstraintDef constraint, string name) =>
        ConstraintNames.AsStored(constraint.Name) == ConstraintNames.AsStored(name);
}
