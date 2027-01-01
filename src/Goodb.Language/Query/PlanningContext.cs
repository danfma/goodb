using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>What the planners of one query share.</summary>
internal sealed class PlanningContext(
    QueryModel query,
    string module,
    string filePath,
    CatalogEntity root,
    EntityCatalog entities,
    NamingConvention convention,
    List<DiagnosticInfo> diagnostics,
    CalledFunctions called
)
{
    private readonly HashSet<string> _computed = new(System.StringComparer.OrdinalIgnoreCase);

    /// <summary>What is told of the names that are resolved, if anything is.</summary>
    public NameIndex? Names { get; init; }

    public QueryModel Query => query;

    /// <summary>Whether the project runs on SQLite alone (059).</summary>
    public bool RunsOnSqliteAlone { get; init; }

    public string Module => module;

    public string FilePath => filePath;

    public CatalogEntity Root => root;

    public EntityCatalog Entities => entities;

    public NamingConvention Convention => convention;

    public List<DiagnosticInfo> Diagnostics => diagnostics;

    /// <summary>
    /// Whether the query reads what the schema declares and cannot be read, which is reported with the schema and
    /// not by the query.
    /// </summary>
    public bool IsUnreadable { get; set; }

    /// <summary>What the statement computes once, each after those that it reads (107).</summary>
    public List<HeldBlock> Held { get; } = [];

    /// <summary>The queries that read rows that the statement holds (107).</summary>
    public Dictionary<QueryBlockModel, HeldRows> HeldQueries { get; } =
        new(ReferenceIdentity<QueryBlockModel>.Instance);

    /// <summary>The caller's values that must not be negative.</summary>
    public List<QueryParameter> NonNegative { get; } = [];

    public int Errors =>
        diagnostics.Count(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error);

    /// <summary>What the functions that the unit calls say of it, and the computed members that it is known to read.</summary>
    public CalledFunctions Called => called;

    /// <summary>What reads a <c>let</c> more than once where it is named once.</summary>
    public LetReaders LetReaders => new(ReadsOf, ReadsOfMember);

    // The most that it may be, whether or not what it is read of can be missing.
    private int ReadsOfMember(string name, LocationInfo location)
    {
        var written = entities.Functions.Written;

        return written.ReadsOfMember(name) > 1 && called.AskMemberAt(location) is { } member
            ? written.Judged(member).WritesOfThis(canBeMissing: true)
            : 1;
    }

    /// <summary>The entity a name stands for, or null after reporting why it is none.</summary>
    public CatalogEntity? Entity(string name, LocationInfo location)
    {
        var entity = entities.Find(name, module);

        if (entity is null)
        {
            diagnostics.Add(entities.Unresolved(query.Name, name, location));
        }

        return entity;
    }

    /// <summary>
    /// The alias in the statement of a source that the query names <paramref name="name"/>. It differs from the name
    /// where a row in scope, or a reference of the row, whose join is named after it, has that alias: inside it, the
    /// source would hide the other one. SQLite does not tell aliases apart by their case.
    /// </summary>
    /// <param name="name">The name in the query.</param>
    /// <param name="visible">The aliases of the rows that can be read where the source is.</param>
    public string Alias(string name, IEnumerable<string> visible)
    {
        var references = root.Model.References.Select(x => x.Name).Where(x => x != query.Alias);

        var taken = new HashSet<string>(
            visible.Concat(references),
            System.StringComparer.OrdinalIgnoreCase
        );

        return Unused(name, taken);
    }

    /// <summary>
    /// How often a call reads each of its arguments (103), or null where it is of the database, which computes each once.
    /// </summary>
    public IReadOnlyList<int>? ReadsOf(FunctionExpression call) =>
        entities.Functions.Written.ReadsOf(call, module);

    /// <summary>
    /// What in the expression reaches a function of the database without <c>@pure</c> (107, 111), as a message says it: a
    /// call, itself or through a function that is written in GoodbQL, or a computed member (106), as far as its text says
    /// that it is one. Null where there is none. What is read by the name of a <c>let</c> is not looked into.
    /// </summary>
    public string? ImpureCallIn(Expression expression) =>
        ImpureCallsIn(expression).Select(x => x.Said).FirstOrDefault();

    /// <summary>The functions whose <c>@pure</c> would let a query be written wherever it is read (111).</summary>
    public IReadOnlyList<string> ImpureFunctionsIn(Expression expression) =>
        [.. ImpureCallsIn(expression).SelectMany(x => x.Functions).Distinct()];

    private IEnumerable<(string Said, IReadOnlyList<string> Functions)> ImpureCallsIn(
        Expression expression
    ) =>
        expression.DescendantsAndSelf().SelectMany(ImpureCallsOf).Where(x => x.Functions.Count > 0);

    private IEnumerable<(string Said, IReadOnlyList<string> Functions)> ImpureCallsOf(
        Expression expression
    ) =>
        expression switch
        {
            FunctionExpression call =>
            [
                (
                    $"calls '{call.Written}'",
                    [.. entities.Functions.ImpureFunctionsOf(call, module)]
                ),
            ],
            PropertyExpression property =>
            [
                ($"reads '{property.Name}'", ImpureFunctionsOf(property.Name, property.Location)),
            ],
            NameExpression path => path
                .Segments.Skip(1)
                .Select(x => ($"reads '{x.Text}'", ImpureFunctionsOf(x.Text, x.Location))),
            SubqueryExpression { ReadBy: null } query => query
                .Query.Select.NamedAlone.Where(x => x.Location is not null)
                .Select(x => ($"reads '{x.Name}'", ImpureFunctionsOf(x.Name, x.Location!))),
            _ => [],
        };

    private IReadOnlyList<string> ImpureFunctionsOf(string member, LocationInfo location)
    {
        var functions = entities.Functions;

        return
            functions.ImpureFunctionsOf(functions.Written.MembersNamed(member)).Any()
            && called.AskMemberAt(location) is { } found
            ? [.. functions.ImpureFunctionsOf([found])]
            : [];
    }

    /// <summary>How the <c>let</c>s of a block are used.</summary>
    public IReadOnlyDictionary<LetClause, LetUse> UsesIn(QueryBlockModel block) =>
        LetUses.Of(
            block,
            LetReaders,
            x => ImpureCallIn(x) is not null,
            x =>
                PagePosition.WrittenAgain(
                    x,
                    mayBoundFirstKey: !entities.Database.IsPostgreSqlAlone()
                )
        );

    /// <summary>
    /// Whether an expression is the body of a function (103), or of a computed member (106), as far as its text says it.
    /// </summary>
    public bool MayWriteBody(Expression expression) =>
        expression switch
        {
            FunctionExpression call => ReadsOf(call) is not null,
            PropertyExpression property => entities.Functions.Written.Members.HasOneNamed(
                property.Name
            ),
            NameExpression path => path.Segments.Skip(1)
                .Any(x => entities.Functions.Written.HasMemberNamed(x.Text)) && !IsOfTheRow(path),
            _ => false,
        };

    // A path to a member of the row, or of one that it refers to, whatever a value has by that name.
    private bool IsOfTheRow(NameExpression path) =>
        path.Segments[0].Text == query.Alias
        && NavigationPath.Resolve(
            root,
            [.. path.Segments.Skip(1).Select(x => x.Text)],
            entities,
            convention,
            out _
        )
            is not null;

    /// <summary>
    /// The alias of a value computed once, which is its own in the whole statement: a <c>let</c> of a collection is
    /// read again inside itself, and SQLite does not tell <c>x</c> from <c>X</c>. '$' keeps it apart from any name
    /// of the query.
    /// </summary>
    public string ComputedAlias(string name)
    {
        var alias = Unused("$" + name, _computed);
        _computed.Add(alias);

        return alias;
    }

    private static string Unused(string name, HashSet<string> taken)
    {
        var alias = name;

        for (var i = 2; taken.Contains(alias); i++)
        {
            alias = name + "#" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return alias;
    }

    /// <summary>Reports the values that the rows of a distinct block cannot be told apart by.</summary>
    public void CheckDistinct(SelectBlock block)
    {
        var comparesNone =
            block.Distinct
            && block
                .Items.OfType<ExpressionItem>()
                .Any(x => x.ValueType is { IsComparable: false });

        if (comparesNone)
        {
            Report(
                DiagnosticDescriptors.InvalidCollectionUse,
                "rows with a 'JsonText' cannot be told apart, which 'distinct' does"
            );
        }

        if (QueryStages.OrdersByWhatIsNotSelected(block))
        {
            Report(DiagnosticDescriptors.UnselectedDistinctKey);
        }
    }

    /// <summary>Reports a problem of the whole query, at its name.</summary>
    public void Report(DiagnosticDescriptor descriptor, params string[] details) =>
        Report(descriptor, query.NameLocation, details);

    /// <summary>Reports a problem of what is written at <paramref name="location"/>.</summary>
    public void Report(
        DiagnosticDescriptor descriptor,
        LocationInfo? location,
        params string[] details
    ) =>
        diagnostics.Add(
            new DiagnosticInfo(
                descriptor,
                location ?? new LocationInfo(filePath, default, default),
                new EquatableArray<string>([query.Name, .. details])
            )
        );
}
