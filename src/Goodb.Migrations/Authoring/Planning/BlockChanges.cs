using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>Where in the block of an <c>alter entity</c> a change stands: constraints go before their members.</summary>
internal enum BlockPosition
{
    Removal,
    Alteration,
    Restoration,
    Addition,
    Computation,
    Keeping,
    Constraint,
}

/// <summary>The changes of one entity: those that run, those that only <c>declare</c> can say, and those after a fill.</summary>
internal sealed class BlockChanges
{
    private readonly List<(BlockPosition Position, ChangeLine Line, string? Member)> _written = [];
    private readonly List<(BlockPosition Position, ChangeLine Line, string? Member)> _declared = [];
    private readonly List<ChangeLine> _completions = [];
    private readonly List<ChangeLine> _aheadOfExternals = [];
    private readonly List<ChangeLine> _aheadOfKeys = [];
    private readonly List<ChangeLine> _unlinked = [];
    private readonly List<ChangeLine> _ownKey = [];
    private readonly List<ChangeLine> _unlinkedFromOwnKey = [];
    private readonly List<ChangeLine> _unlinkedAheadOfExternals = [];
    private readonly List<IReadOnlyList<string>> _undecided = [];
    private readonly List<DiagnosticInfo> _refused = [];

    public IReadOnlyList<ChangeLine> Written => InOrder(_written);

    public IReadOnlyList<ChangeLine> Declared => InOrder(_declared);

    /// <summary>
    /// What <c>declare</c> says before any change of a key: what is removed by a name that the change would give other
    /// columns, and the references that it lets go of, since keeping one reads the key of its target.
    /// </summary>
    public IReadOnlyList<ChangeLine> Ahead => [.. _aheadOfKeys, .. _unlinked];

    /// <summary>
    /// What <c>declare</c> says next of an entity whose primary key loses a reference: the key goes, and then the reference.
    /// </summary>
    public IReadOnlyList<ChangeLine> WithOwnKey => [.. _ownKey, .. _unlinkedFromOwnKey];

    /// <summary>What is removed or let go of before an external entity has another key, for the same reasons.</summary>
    public IReadOnlyList<ChangeLine> AheadOfExternals =>
        [.. _aheadOfExternals, .. _unlinkedAheadOfExternals];

    /// <summary>What finishes a change once a person has filled the rows that exist.</summary>
    public IReadOnlyList<ChangeLine> Completions => _completions;

    /// <summary>What only a person decides, each as the comments over a <c>todo</c>.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Undecided => _undecided;

    /// <summary>What keeps the migration from being written at all.</summary>
    public IReadOnlyList<DiagnosticInfo> Refused => _refused;

    public void LeaveUndecided(IReadOnlyList<string> comments) => _undecided.Add(comments);

    public void Refuse(DiagnosticInfo refusal) => _refused.Add(refusal);

    /// <summary>Whether a statement of a person has to stand before the completions.</summary>
    public bool NeedsFill { get; private set; }

    /// <param name="position">Where it stands.</param>
    /// <param name="line">The change.</param>
    /// <param name="isDeclared">Whether only <c>declare</c> can say it.</param>
    /// <param name="member">The member that it writes, if it writes one.</param>
    public void Add(
        BlockPosition position,
        ChangeLine line,
        bool isDeclared = false,
        string? member = null
    ) => (isDeclared ? _declared : _written).Add((position, line, member));

    /// <summary>Puts a comment over the change that writes a member.</summary>
    public void Warn(string member, string comment)
    {
        var at = _written.FindIndex(x => x.Member == member);

        if (at >= 0)
        {
            var (position, line, _) = _written[at];
            var warned = line with { Comments = [.. line.Comments ?? [], comment] };
            _written[at] = (position, warned, member);
        }
    }

    public void Keep(RemovalPlace place, ChangeLine line, bool isDeclared)
    {
        switch (place)
        {
            case RemovalPlace.AheadOfExternals:
                _unlinkedAheadOfExternals.Add(line);
                break;
            case RemovalPlace.AheadOfKeys:
                _unlinked.Add(line);
                break;
            case RemovalPlace.WithOwnKey:
                _unlinkedFromOwnKey.Add(line);
                break;
            default:
                Add(BlockPosition.Keeping, line, isDeclared);
                break;
        }
    }

    public void Remove(RemovalPlace place, ChangeLine line, bool isDeclared)
    {
        switch (place)
        {
            case RemovalPlace.AheadOfExternals:
                _aheadOfExternals.Add(line);
                break;
            case RemovalPlace.AheadOfKeys:
                _aheadOfKeys.Add(line);
                break;
            case RemovalPlace.WithOwnKey:
                _ownKey.Add(line);
                break;
            default:
                Add(BlockPosition.Removal, line, isDeclared);
                break;
        }
    }

    public void Complete(ChangeLine line, bool needsFill)
    {
        _completions.Add(line);
        NeedsFill |= needsFill;
    }

    private static List<ChangeLine> InOrder(
        List<(BlockPosition Position, ChangeLine Line, string? Member)> lines
    ) => [.. lines.OrderBy(x => x.Position).Select(x => x.Line)];
}
