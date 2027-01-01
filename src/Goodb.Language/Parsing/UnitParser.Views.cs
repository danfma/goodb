using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

// 099: the query of a view, which is that of a unit without parameters. Its name and its annotations are the SchemaParser's.
internal sealed partial class UnitParser
{
    private const string ViewWord = "view";

    // The view whose query is being read; null in every other unit.
    private string? _viewName;

    // Whether it keeps its rows, and so takes 'rules', which the SchemaParser reads.
    private bool _isMaterialized;

    // As ParseUnit, for what is no unit: one that has an error is skipped whole.
    private void ParseDeclaredView(List<QueryModel> views, bool isMaterialized)
    {
        var start = _pos;
        var reported = _diagnostics.Count;
        BeginUnit();
        _end = null;
        _names.Clear();
        _said?.EndUnit();

        var view = ParseView(isMaterialized);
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

    // view := 'view' Name '{' from … select ['rules' '{' … '}'] '}'
    private QueryModel? ParseView(bool isMaterialized)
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

        return ParseViewOf(name, nameLocation, isMaterialized);
    }

    // What follows the name.
    private QueryModel? ParseViewOf(string name, LocationInfo nameLocation, bool isMaterialized)
    {
        _viewName = name;
        _isMaterialized = isMaterialized;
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

        ExpectAtCursor("from", "let");
        var start = Current.Start;

        if (!IsKeyword("from") && !IsKeyword("let"))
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

        SkipRules();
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

    // A materialized view has them after its query, and the SchemaParser reads them.
    private bool EndsAtRulesOfView(bool isNested) =>
        _isMaterialized && _viewName is not null && !isNested && StartsRules();

    private bool RefuseRulesOfView(bool isNested)
    {
        if (_viewName is not { } view || isNested || !StartsRules())
        {
            return false;
        }

        _diagnostics.Add(
            Located(
                DiagnosticDescriptors.InvalidView,
                Current,
                $"View '{view}' has 'rules', which only a materialized view takes; write '@materialized' before it, or remove them"
            )
        );

        return true;
    }

    private bool StartsRules() => IsKeyword("rules") && Peek().Kind == TokenKind.LeftBrace;

    private void SkipRules()
    {
        while (_isMaterialized && StartsRules())
        {
            _pos++;
            SkipBalancedBraces();
        }
    }
}
