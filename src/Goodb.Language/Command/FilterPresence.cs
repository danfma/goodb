using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// What the <c>where</c> of an <c>update</c> shows to be there, for the <c>set</c> and the <c>returning</c> of a row that
/// passed it (#472): what is asked for with <c>is not null</c> at the top of a condition, or joined there by <c>&amp;&amp;</c>.
/// Nothing under an <c>||</c> or a <c>!</c> is, and nothing beside a <c>when</c>, which takes the condition away.
/// </summary>
/// <param name="Parameters">The parameters that are there.</param>
/// <param name="Members">The members of the row, references too, that are there.</param>
internal sealed record FilterPresence(
    ImmutableHashSet<string> Parameters,
    ImmutableHashSet<string> Members
)
{
    private static readonly ImmutableHashSet<string> NoNames = ImmutableHashSet.Create<string>(
        System.StringComparer.Ordinal
    );

    /// <summary>That of a command that shows nothing.</summary>
    public static FilterPresence Nothing { get; } = new(NoNames, NoNames);

    /// <summary>The shape with its members that are there marked so.</summary>
    public ReturningShape Marked(ReturningShape shape) =>
        Members.Count == 0
            ? shape
            : shape with
            {
                Members = new EquatableArray<SelectedMember>([
                    .. shape.Members.Select(x =>
                        x.Path is null && Members.Contains(x.Name) ? x with { IsPresent = true } : x
                    ),
                ]),
            };

    /// <summary>What is there for the <c>set</c>, which reads the row as it was.</summary>
    public static FilterPresence BeforeTheWrite(CommandModel command)
    {
        if (command.Kind != CommandKind.Update)
        {
            return Nothing;
        }

        var asked = command
            .Filters.Where(x => x.When.Count == 0 && x.Alternatives.Count == 0)
            .SelectMany(x => Required(x.Condition))
            .OfType<NullTestExpression>()
            .Where(x => x.Negated)
            .Select(x => x.Operand.Unwrapped)
            .ToList();

        return new FilterPresence(
            NoNames.Union(asked.OfType<ParameterExpression>().Select(x => x.Name)),
            NoNames.Union(
                asked
                    .OfType<NameExpression>()
                    .Where(x => x.Segments.Count == 2 && x.ReadsMemberOf(command.Alias))
                    .Select(x => x.Segments[1].Text)
            )
        );
    }

    /// <summary>The parameters that the <c>where</c> shows and the <c>set</c> reads.</summary>
    public static ImmutableHashSet<string> ReadByTheSet(CommandModel command)
    {
        var shown = BeforeTheWrite(command).Parameters;

        return shown.Count == 0
            ? shown
            : shown.Intersect(command.Assignments.SelectMany(x => ParametersOf(x.Value)));
    }

    /// <summary>
    /// What is there for the <c>returning</c>, which reads the row as the <c>set</c> left it: no member that the <c>set</c>
    /// writes, or that shares a column with one that it writes, and none that the database computes from others.
    /// </summary>
    public static FilterPresence AfterTheWrite(
        CommandModel command,
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        var before = BeforeTheWrite(command);

        if (before.Members.Count == 0)
        {
            return before;
        }

        var columns = EntityColumns.ColumnsByMember(
            root.Model,
            x => entities.ColumnsOf(root, x, convention),
            convention
        );

        IEnumerable<string> ColumnsOf(string member) =>
            columns.TryGetValue(member, out var found) ? found : [];

        var writtenMembers = command.Assignments.Select(x => x.Column).ToList();

        var writtenColumns = new HashSet<string>(
            writtenMembers.SelectMany(ColumnsOf),
            System.StringComparer.Ordinal
        );

        return before with
        {
            Members =
            [
                .. before.Members.Where(x =>
                    !writtenMembers.Contains(x)
                    && !ColumnsOf(x).Any(writtenColumns.Contains)
                    && !root.Model.Properties.Any(y => y.Name == x && y.Kept is not null)
                ),
            ],
        };
    }

    private static IEnumerable<string> ParametersOf(CommandValue value) =>
        value.Kind == CommandValueKind.Parameter
            ? [value.Text]
            : value.Tree?.DescendantsAndSelf().OfType<ParameterExpression>().Select(x => x.Name)
                ?? [];

    // Parentheses around conditions joined by '&&' do not make one condition of them.
    private static IEnumerable<Expression> Required(Expression condition) =>
        condition.Unwrapped.Conjuncts().SelectMany(x => x is GroupedExpression ? Required(x) : [x]);
}
