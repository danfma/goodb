using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>A view as a file declares it (099).</summary>
/// <param name="Module">Its module.</param>
/// <param name="Model">The view, with its query.</param>
/// <param name="Table">What it is in the database, where a table may have the same name.</param>
internal sealed record ViewShape(string Module, EntityModel Model, TableRef Table)
{
    public string Name => Model.Name;

    /// <summary>What it declares of one that something else makes; null for one of the migrations.</summary>
    public EntityShape? External { get; init; }

    /// <summary>The tables and the views that its query names, as far as <see cref="InOrder"/> knows them.</summary>
    public IReadOnlyCollection<TableRef> Reads { get; private init; } = [];

    public bool IsMaterialized => Model.View?.IsMaterialized == true;

    /// <summary>The text of its query, and of the <c>rules</c> after it, as it is written.</summary>
    public string Text => Model.View?.Query?.ViewText ?? string.Empty;

    /// <summary>The functions of the database that its query calls (042).</summary>
    public IReadOnlyList<ViewCall> Calls { get; private init; } = [];

    /// <summary>
    /// The functions of the language (105) that its query calls without <c>std.</c>, each once: where the module declares one
    /// of that name, the call is of that one.
    /// </summary>
    public IEnumerable<string> LanguageNamesAlone =>
        Model
            .View?.Query?.Body.Expressions.OfType<FunctionExpression>()
            .Where(x => x is { IsOfTheDatabase: false, IsNamedAlone: true })
            .Select(x => x.Name)
            .Distinct()
        ?? [];

    /// <summary>
    /// Whether it has a <c>select distinct (…)</c>, which is the call of a <c>function distinct</c> where the module has one.
    /// </summary>
    public bool HasDistinctBeforeParenthesis
    {
        get
        {
            var tokens = Lexer.Tokenize(Text, out _);

            return tokens
                .Skip(2)
                .Where(
                    (x, i) =>
                        x.Kind == TokenKind.LeftParen
                        && tokens[i + 1].Text == UnitParser.DistinctFunction
                        && tokens[i].Text == "select"
                )
                .Any();
        }
    }

    /// <summary>
    /// Whether both say the same, whatever the layout. A view whose text is the same reads the same members, so that
    /// what became of those is told by their own entities.
    /// </summary>
    public bool Says(ViewShape other) =>
        (External, other.External) switch
        {
            (null, null) => SaysTheQueryOf(other),
            ({ } one, { } another) => one.HasTableOf(another)
                && MembersOf(one).SequenceEqual(MembersOf(another)),
            _ => false,
        };

    public static ViewShape OfExternal(EntityShape view) =>
        new(view.Module, view.Model, view.Table) { External = view };

    private bool SaysTheQueryOf(ViewShape other) =>
        Model.NameOverride == other.Model.NameOverride
        && Model.SchemaOverride == other.Model.SchemaOverride
        && IsMaterialized == other.IsMaterialized
        && WordsOf(Text).SequenceEqual(WordsOf(other.Text))
        // 'select distinct (…)' is a call where the module declares that function, and distinct values elsewhere. So is
        // 'lower(…)', which is of the language elsewhere (105).
        && Calls.SequenceEqual(other.Calls);

    /// <summary>
    /// The views of the modules, each after those that it reads. One whose place is not known is last, and never left
    /// out: a view that is not here is one to drop.
    /// </summary>
    public static IReadOnlyList<ViewShape> InOrder(
        IReadOnlyList<SchemaModel> modules,
        NamingConvention convention,
        TargetDatabase target
    )
    {
        var views = modules
            .SelectMany(x => x.Views, (module, view) => Of(module, view, convention))
            .ToList();

        if (views.Count == 0)
        {
            return views;
        }

        var project = EntitiesWithViews.Of(
            ModuleFunctions.DeclaredByModules(modules),
            new ProjectSettings(null, null, convention, new EquatableArray<FileLink>([]))
            {
                Database = target,
            }
        );

        var places = project
            .Views.Views.Select((x, i) => (Name: (x.Module, x.Model.Name), Place: (x.Tables, i)))
            .ToDictionary(x => x.Name, x => x.Place);

        return
        [
            .. views
                .Select(x =>
                    places.TryGetValue((x.Module, x.Name), out var found)
                        ? (View: x with { Reads = found.Tables }, Place: found.i)
                        : (View: x, Place: int.MaxValue)
                )
                .OrderBy(x => x.Place)
                .Select(x => x.View),
        ];
    }

    /// <summary>
    /// Those that <paramref name="isOne"/> picks, and those that read one of them, themselves or through others.
    /// </summary>
    /// <param name="ordered">The views, each after those that it reads.</param>
    /// <param name="isOne">Whether the view is one of those that are asked about.</param>
    public static IReadOnlyList<ViewShape> WithReaders(
        IReadOnlyList<ViewShape> ordered,
        Func<ViewShape, bool> isOne
    )
    {
        var found = new List<ViewShape>();

        foreach (var view in ordered)
        {
            if (isOne(view) || view.Reads.Any(x => found.Any(y => y.Table == x)))
            {
                found.Add(view);
            }
        }

        return found;
    }

    private static IEnumerable<MemberShape> MembersOf(EntityShape view) =>
        view.Members.OrderBy(x => x.Name, StringComparer.Ordinal);

    // The ';' between two clauses or members is a line end too. Before what goes on with the expression above it, it
    // is not.
    private static List<string> WordsOf(string text)
    {
        var tokens = Lexer.Tokenize(text, out _);

        return
        [
            .. tokens
                .Where(
                    (x, i) =>
                        x.Kind != TokenKind.Semicolon
                        || (i + 1 < tokens.Count && tokens[i + 1].Text is "-" or "+" or "(" or "[")
                )
                .Select(x => $"{x.Kind} {x.Text}"),
        ];
    }

    private static ViewShape Of(
        SchemaModel module,
        EntityModel view,
        NamingConvention convention
    ) =>
        new(
            module.ModuleName,
            view,
            EntityTables.Of(view, EntityTables.SchemaOf(module, convention), convention)
        )
        {
            Calls =
            [
                .. ViewCalls.Of(
                    view,
                    module.ModuleName,
                    name => module.ModuleFunctions.Any(x => x.Name == name)
                ),
            ],
        };
}
