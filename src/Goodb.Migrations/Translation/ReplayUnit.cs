using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Translation;

/// <summary>
/// The steps that are taken to the database as one change: those of a statement, or of statements that only make sense
/// together, as a <c>rename</c> and the <c>alter</c> that restates what it renamed.
/// </summary>
internal sealed class ReplayUnit
{
    private readonly List<ReplayStep> _steps = [];

    public ReplayUnit(ReplayStep first) => _steps.Add(first);

    public IReadOnlyList<ReplayStep> Steps => _steps;

    public SchemaState Before => _steps[0].Before;

    public SchemaState After => _steps[^1].After;

    /// <summary>The statement that an error of the unit is told of.</summary>
    public ChangeStatement Statement => _steps[^1].Statement;

    /// <summary>Each <c>alter entity</c> of it, once.</summary>
    public IEnumerable<AlterEntity> Alterations =>
        _steps
            .Select(x => x.Statement)
            .Distinct(ReferenceEqualityComparer.Instance)
            .OfType<AlterEntity>();

    public bool IsRun => _steps[0].Statement is SqlBlock or Declare or Todo or DataStatement;

    public void Add(ReplayStep step) => _steps.Add(step);

    /// <summary>The units of the steps of one migration, in order: one for each statement, but those that belong together.</summary>
    public static IReadOnlyList<ReplayUnit> Of(IReadOnlyList<ReplayStep> steps)
    {
        var units = new List<ReplayUnit>();

        foreach (var step in steps)
        {
            if (units.Count > 0 && units[^1].Takes(step))
            {
                units[^1].Add(step);
            }
            else
            {
                units.Add(new ReplayUnit(step));
            }
        }

        return units;
    }

    private bool Takes(ReplayStep step)
    {
        var last = _steps[^1].Statement;

        return ReferenceEquals(last, step.Statement)
            || (last, step.Statement) switch
            {
                (RenameEntity rename, AlterEntity alter) => rename.To.Name == alter.Entity.Name
                    && rename.To.Module == alter.Entity.Module,
                (RenameModule rename, AlterModule alter) => rename.To.Name == alter.Module.Name,
                _ => false,
            };
    }
}
