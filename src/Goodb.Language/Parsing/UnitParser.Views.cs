using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

// 099: the query of a view, which is that of a unit without parameters. Its name and its annotations are the SchemaParser's.
internal sealed partial class UnitParser
{
    private const string ViewWord = "view";

    // The view whose query is being read; null in every other unit.
    private string? _viewName;

    // As ParseUnit, for what is no unit: one that has an error is skipped whole.
    private void ParseDeclaredView(List<QueryModel> views)
    {
        var start = _pos;
        var reported = _diagnostics.Count;
        BeginUnit();
        _end = null;
        _names.Clear();
        _said?.EndUnit();

        var view = ParseView();
        _viewName = null;
        RefuseAliasesOfModules();

        // Whatever else was found wrong with it follows from the alias (035).
        if (_isAbandoned)
        {
            _diagnostics.RemoveRange(reported, _diagnostics.Count - reported);
        }

        if (_isAbandoned || _diagnostics.Count > reported)
        {
            DropSyntaxErrorsAfter(reported);
            _pos = EndOfUnit(start, inGroup: false);
        }
        else if (view is not null)
        {
            views.Add(view);
        }

        ReportPrefixedNames(start);
    }

    // view := 'view' Name '{' from … select '}'
    private QueryModel? ParseView()
    {
        _pos++; // 'view'

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a view name after 'view'");

            return null;
        }

        var name = Current.Text;
        var nameLocation = LocationOf(Current);
        _pos++;

        return ParseViewOf(name, nameLocation);
    }

    // What follows the name.
    private QueryModel? ParseViewOf(string name, LocationInfo nameLocation)
    {
        _viewName = name;
        DeclareScope();

        if (Current.Kind == TokenKind.LeftParen)
        {
            Error("a view takes no parameters; write a query that reads the view and filters it");

            return null;
        }

        if (!Expect(TokenKind.LeftBrace, "'{' to open the query of the view"))
        {
            return null;
        }

        ExpectAtCursor("from");
        var start = Current.Start;

        if (!IsKeyword("from"))
        {
            Error($"a view starts with 'from', not with '{Describe(Current)}'");

            return null;
        }

        _inQuery = true;
        var block = ParseBlock(isNested: false);
        _inQuery = false;

        if (block is null)
        {
            return null;
        }

        var end = Current.Start;
        Expect(TokenKind.RightBrace, "'}' to close the view");

        if (!block.HasSelect)
        {
            Error($"view '{name}' is missing a 'select' clause");
        }

        if (QueryLimits.Of(block, nameLocation) is var (location, message))
        {
            _diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.SyntaxError,
                    location,
                    new EquatableArray<string>([message])
                )
            );

            return null;
        }

        return new QueryModel(
            name,
            new EquatableArray<QueryParameter>([]),
            block,
            NameLocation: nameLocation
        )
        {
            IsOfAView = true,
            ViewText = _source.Substring(start, end - start).TrimEnd(),
            Unfinished = Unfinished(),
        };
    }

    // Those of an entity, which are written where the query of a view ends.
    private bool RefuseRulesOfView(bool isNested)
    {
        if (
            _viewName is not { } view
            || isNested
            || !IsKeyword("rules")
            || Peek().Kind != TokenKind.LeftBrace
        )
        {
            return false;
        }

        _diagnostics.Add(
            Located(
                DiagnosticDescriptors.InvalidView,
                Current,
                $"View '{view}' has 'rules', which a view does not take; remove them"
            )
        );

        return true;
    }
}
