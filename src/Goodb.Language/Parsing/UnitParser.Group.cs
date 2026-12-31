using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

// 087: 'group <rows> by <key>, … into <name>' inside a query block.
internal sealed partial class UnitParser
{
    private bool ParseGroup(BlockBody body, int blockMark)
    {
        var groupStart = _pos;

        if (!CheckGroupPlacement(body, LocationOf(Current)))
        {
            return false;
        }

        _pos++; // 'group'

        if (ParseGroupedRows(blockMark) is not { } rows)
        {
            return false;
        }

        ExpectAtCursor("by");

        if (!IsKeyword("by"))
        {
            ReportInvalidGroup(
                LocationOf(Current),
                "expected 'by' after the grouped rows of 'group'"
            );

            return false;
        }

        _pos++; // 'by'

        if (ParseGroupKeys() is not { } keys)
        {
            return false;
        }

        ExpectAtCursor("into");

        if (!IsKeyword("into"))
        {
            ReportInvalidGroup(
                LocationOf(Current),
                "expected 'into <name>' after the keys of 'group … by …'"
            );

            return false;
        }

        _pos++; // 'into'

        if (ParseGroupAlias(blockMark, groupStart) is not var (alias, aliasLocation))
        {
            return false;
        }

        var clause = new GroupClause(
            rows,
            new EquatableArray<GroupKey>([.. keys]),
            alias,
            aliasLocation,
            LocationOf(_tokens[groupStart])
        );

        var preGroupNames = _names.Snapshot();

        _names.EnterGroup(
            blockMark,
            new ScopedName(alias, NameOrigin.Group, aliasLocation)
            {
                Group = clause,
                PreGroupNames = preGroupNames,
            }
        );

        body.Clauses.Add(clause);
        body.Group = clause;
        body.HasSkip = false;
        body.HasTake = false;

        return true;
    }

    private bool CheckGroupPlacement(BlockBody body, LocationInfo location)
    {
        if (body.Group is not null)
        {
            ReportInvalidGroup(location, "a query can have only one 'group' clause");

            return false;
        }

        if (body.Select is not null)
        {
            ReportInvalidGroup(location, "'group' must appear before 'select'");

            return false;
        }

        if (body.Clauses.Any(IsOfOrderedRows))
        {
            ReportInvalidGroup(
                location,
                "'group' must appear before 'order by', 'skip', 'take', and 'pick'"
            );

            return false;
        }

        return true;
    }

    private (string Alias, LocationInfo Location)? ParseGroupAlias(int blockMark, int groupStart)
    {
        if (Current.Kind != TokenKind.Identifier || IsReserved(Current.Text))
        {
            ReportInvalidGroup(
                LocationOf(Current),
                $"expected a group name after 'into' but found '{Describe(Current)}'"
            );

            return null;
        }

        var aliasToken = Current;
        var alias = aliasToken.Text;
        var aliasLocation = LocationOf(aliasToken);
        _pos++;

        RefuseReservedName(aliasToken);
        CheckAlias(aliasToken, $"group … into {alias}");

        if (_names.TakenBefore(blockMark, alias) is { } taken)
        {
            ReportName(aliasToken, alias, taken);
        }

        _said?.Declare(aliasToken, NameKind.GroupAlias);
        _said?.Covers(aliasToken, _tokens[groupStart], aliasToken);

        return (alias, aliasLocation);
    }

    private GroupedRows? ParseGroupedRows(int blockMark)
    {
        // Only a row of this block is grouped: no 'let', and no row of an outer query.
        CursorHere?.Takes(
            new ExpectedValue(
                _cursor!.CurrentScope with
                {
                    Names =
                    [
                        .. _names.Snapshot().Skip(blockMark).Where(x => x.Origin == NameOrigin.Row),
                    ],
                    Parameters = [],
                    Bindings = [],
                },
                OpensQuery: false
            )
            {
                IsNameOnly = true,
            }
        );

        if (Current.Kind == TokenKind.LeftBrace)
        {
            return ParseGroupedShape();
        }

        if (
            Current.Kind != TokenKind.Identifier
            || (IsKeyword("by") && !_names.IsRow("by") && Peek().Text != "by")
            || (IsKeyword("into") && !_names.IsRow("into") && Peek().Text != "by")
            || IsReserved(Current.Text)
        )
        {
            ReportInvalidGroup(
                LocationOf(Current),
                "expected a row alias or '{ … }' after 'group'"
            );

            return null;
        }

        var token = Current;
        var location = LocationOf(token);
        _said?.Use(token, _names);
        _pos++;

        return new GroupedRows(
            token.Text,
            location,
            new EquatableArray<CompositionMember>([]),
            location
        );
    }

    private GroupedRows? ParseGroupedShape()
    {
        var openLocation = LocationOf(Current);
        _pos++; // '{'

        var members = new List<CompositionMember>();
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        var names = NamesOfItems();

        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            CursorHere?.Takes(
                new ExpectedValue(
                    _cursor!.CurrentScope with
                    {
                        Parameters = [],
                        Bindings = [],
                    },
                    OpensQuery: false
                )
                {
                    IsNameOnly = true,
                }
            );

            if (Current.Kind != TokenKind.Identifier)
            {
                ReportInvalidGroupKeyOrRows(
                    LocationOf(Current),
                    $"expected a member name in 'group {{ … }}' but found '{Describe(Current)}'"
                );

                return null;
            }

            if (
                ParseNamedOrPathMember(
                    NameKind.ResultMember,
                    "a computed member in 'group { … }' must be named, as in 'net = …'",
                    names
                )
                is not var (name, value, nameLocation, _)
            )
            {
                return null;
            }

            if (!seen.Add(name))
            {
                ReportInvalidGroup(
                    nameLocation,
                    $"duplicate member name '{name}' in 'group {{ … }}'; write 'name = …' to distinguish them"
                );

                return null;
            }

            members.Add(new CompositionMember(name, value, nameLocation));
            EndUnitBlockItem();
        }

        if (!Expect(TokenKind.RightBrace, "'}' to close 'group { … }'"))
        {
            return null;
        }

        if (members.Count == 0)
        {
            ReportInvalidGroup(openLocation, "'group { }' must list at least one member to keep");

            return null;
        }

        return new GroupedRows(
            Alias: null,
            AliasLocation: null,
            new EquatableArray<CompositionMember>([.. members]),
            openLocation
        );
    }

    private List<GroupKey>? ParseGroupKeys()
    {
        var isMissingBeforeClause =
            (IsKeyword("into") || IsKeyword("select"))
            && Peek().Kind
                is not (
                    TokenKind.Dot
                    or TokenKind.QuestionDot
                    or TokenKind.Equals
                    or TokenKind.Comma
                )
            && Peek().Text != "into";

        if (
            Current.Kind is TokenKind.RightBrace or TokenKind.RightParen or TokenKind.EndOfFile
            || isMissingBeforeClause
        )
        {
            ReportInvalidGroup(
                LocationOf(Current),
                "expected at least one grouping key after 'by'"
            );

            return null;
        }

        var keys = new List<GroupKey>();
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        var names = NamesOfItems();

        do
        {
            if (
                ParseNamedOrPathMember(
                    NameKind.GroupKey,
                    "a computed key in 'by' must be named, as in 'key = …'",
                    names
                )
                is not var (name, value, nameLocation, startLocation)
            )
            {
                return null;
            }

            // 'g.each' is an item of the group, and 'g.' gives the keys too.
            if (name == EachForm.Word)
            {
                _diagnostics.Add(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.GroupKeyNamedEach,
                        nameLocation,
                        new EquatableArray<string>([])
                    )
                );

                return null;
            }

            if (!seen.Add(name))
            {
                ReportInvalidGroup(
                    nameLocation,
                    $"duplicate key name '{name}' in 'by'; write 'name = …' to distinguish them"
                );

                return null;
            }

            keys.Add(new GroupKey(name, value, nameLocation, startLocation));
        } while (ConsumeToken(TokenKind.Comma));

        return keys;
    }

    private (
        string Name,
        Expression Value,
        LocationInfo NameLocation,
        LocationInfo StartLocation
    )? ParseNamedOrPathMember(
        NameKind declaredKind,
        string computedMessage,
        IReadOnlyCollection<string>? names = null
    )
    {
        var start = Current;
        var startLocation = LocationOf(start);
        var isNamed = Current.Kind == TokenKind.Identifier && Peek().Kind == TokenKind.Equals;

        if (isNamed)
        {
            _said?.Declare(start, declaredKind);
            _pos += 2;
        }

        if (
            ParseExpression(place: new() { TakenNames = isNamed ? [] : names ?? [] })
            is not { } value
        )
        {
            return null;
        }

        if (isNamed)
        {
            _said?.Covers(start, start, _tokens[_pos - 1]);

            return (start.Text, value, startLocation, startLocation);
        }

        if (value is not NameExpression path)
        {
            ReportInvalidGroup(startLocation, computedMessage);

            return null;
        }

        var last = path.Segments[path.Segments.Count - 1];

        return (last.Text, path.NamedByItself(), last.Location, startLocation);
    }

    private bool RefuseQueryClauseOfCommand() => RefuseRowLockOfCommand() || RefuseGroupOfCommand();

    private bool RefuseGroupOfCommand()
    {
        if (!IsKeyword("group"))
        {
            return false;
        }

        ReportInvalidGroup(LocationOf(Current), "'group' is not allowed in a mutation");

        return true;
    }

    private void ReportInvalidGroup(LocationInfo location, string message) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.InvalidGroupClause,
                location,
                new EquatableArray<string>([message])
            )
        );

    private void ReportInvalidGroupKeyOrRows(LocationInfo location, string message) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.InvalidGroupKeyOrRows,
                location,
                new EquatableArray<string>([message])
            )
        );

    private void ReportInvalidGroupScope(LocationInfo location, string message) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.InvalidGroupScopeUse,
                location,
                new EquatableArray<string>([message])
            )
        );
}
