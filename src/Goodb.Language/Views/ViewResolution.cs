using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Views;

/// <summary>
/// Gives each <c>view</c> of a project its members (099): those of what its query selects, which is planned as every
/// query is, against the entities and the views that it reads. One that has something wrong lacks its members, so that
/// nothing is said of the units that read it.
/// </summary>
/// <param name="project">The entities, which know each view by its name.</param>
/// <param name="names">Told what the names in the queries of the views name; null where nobody asks.</param>
internal sealed class ViewResolution(ProjectEntities project, NameIndex? names)
{
    private readonly List<ResolvedView> _views = [];

    private readonly List<DiagnosticInfo> _problems = [];

    /// <param name="declared">The views of the project.</param>
    /// <param name="cancellationToken">Looked at before each view.</param>
    public ResolvedViews Resolve(
        IReadOnlyList<DeclaredView> declared,
        CancellationToken cancellationToken
    )
    {
        var byName = declared.ToDictionary(x => x.FullName, StringComparer.Ordinal);

        var order = new ViewOrder(
            (name, module) =>
                project.Meant(name, module) is { Model.IsView: true } meant
                && byName.TryGetValue($"{meant.Module}.{meant.Model.Name}", out var view)
                    ? view
                    : null
        );

        foreach (var view in declared)
        {
            order.Add(view);
        }

        _problems.AddRange(order.Cycles.Select(ViewRules.ReadsItself));

        foreach (var view in order.Ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (
                Resolved(view, cancellationToken)
                is not { View: var resolved, NamesWithheldType: var namesWithheldType }
            )
            {
                continue;
            }

            _views.Add(resolved);

            // Before the next one, which may read it.
            project.GiveMembers(
                view.Schema.ModuleName,
                Declared(resolved.Model),
                namesWithheldType
            );
        }

        return new ResolvedViews(_views, _problems);
    }

    // The view with its members, or null after reporting why it has none. One that reads a view without members, as
    // those of a cycle are, has none either, and that is not said again.
    private (ResolvedView View, bool NamesWithheldType)? Resolved(
        DeclaredView view,
        CancellationToken cancellationToken
    )
    {
        if (view.Model.View?.Query is not { } written)
        {
            return null;
        }

        var problems = ViewRules
            .Problems(written)
            .Concat(
                ViewRules.CallsOfWritten(written, view.Schema.ModuleName, project.Functions.Written)
            )
            .Where(x => !written.Unfinished.Explains(x))
            .ToList();

        if (problems.Count > 0)
        {
            _problems.AddRange(problems);

            return null;
        }

        var query = AsShape(written);

        var judged = QueryJudge.Judge(
            new QueryFile(
                view.Schema.ModuleName,
                view.Schema.FilePath,
                new EquatableArray<QueryModel>([query]),
                new EquatableArray<DiagnosticInfo>([])
            ),
            project,
            names,
            cancellationToken
        );

        if (!judged.ReachesLackingEntity)
        {
            _problems.AddRange(judged.Diagnostics);
        }

        var members = judged
            .Queries.Concat(judged.OfWithheldTypes)
            .SelectMany(x => ViewRules.ReadsOfMembers(written, x.Plan.Members))
            .ToList();

        if (members.Count > 0)
        {
            _problems.AddRange(members);

            return null;
        }

        return
            judged.Queries.Concat(judged.OfWithheldTypes).ToList()
                is [{ Plan: { Shape: { } shape, Statement: SelectBlock block } plan }]
            && ViewMembers.Of(query, shape, block, _problems) is { } selected
            && Resolved(view, selected, block, plan, MaterializedViewRules.ReadsClock(written))
                is { } resolved
            ? (resolved, judged.OfWithheldTypes.Count > 0)
            : null;
    }

    private ResolvedView? Resolved(
        DeclaredView view,
        IReadOnlyList<ViewMember> members,
        SelectBlock block,
        PlannedQuery plan,
        bool readsClock
    )
    {
        var tables = StatementTables.Of(block);

        var model = view.Model with
        {
            LacksMembers = false,
            Properties = new EquatableArray<PropertyModel>([
                .. members.Select(x => x.Value).OfType<PropertyModel>(),
            ]),
            References = new EquatableArray<ReferenceModel>([
                .. members.Select(x => x.Reference).OfType<ReferenceModel>(),
            ]),
            View = view.Model.View! with
            {
                Reads = new EquatableArray<string>([.. project.EntitiesOf(tables)]),
            },
        };

        var naming = project.Settings.Naming;

        var refused = ProblemsOfNames(model, naming).ToList();

        if (refused.Count > 0)
        {
            _problems.AddRange(refused);

            return null;
        }

        var problemsOfRules = MaterializedViewRules.ProblemsOfRules(model, project).ToList();
        var catalog = new EntityCatalog(project, unitNamespace: string.Empty);

        var seen = new CatalogEntity(
            model,
            view.Schema.ModuleName,
            EntityTables.SchemaOf(view.Schema, naming),
            model.Name
        );

        var name = EntityTables.Of(model, seen.DefaultSchema, naming);
        var readsViews = _views.Where(x => tables.Contains(x.Name)).ToList();

        var resolved = new ResolvedView(
            model,
            view.Schema.ModuleName,
            view.Schema.FilePath,
            name,
            [.. members.SelectMany(x => ColumnsOf(x, seen, catalog))],
            // A column that only says whether a reference is there is none of the view.
            block with
            {
                Items = new EquatableArray<SqlSelectItem>([
                    .. members.SelectMany(x => x.Ordinals).Select(x => block.Items[x]),
                ]),
            },
            plan.Binds
        )
        {
            Tables = tables,
            ReadsViews = readsViews,
            OwnExternalReads = project.ExternalAmong(tables),
            // A rule that names what is not there makes no index.
            Indexes =
                problemsOfRules.Count == 0
                    ? IndexDefinitions.Of(
                        model,
                        name.Name,
                        project.Targets,
                        naming,
                        new DeclaredFunctions(view.Schema.ModuleName, project.Functions.Find)
                    )
                    : [],
            ReadsClock = readsClock || readsViews.Any(x => x.ReadsClock),
        };

        // Its members are known all the same, so that the units that read it are read.
        _problems.AddRange(problemsOfRules);
        _problems.AddRange(MaterializedViewRules.Problems(resolved, project));

        return resolved;
    }

    // The view as the names of the units find its members. One that is selected by its name alone, as 'r.total', is
    // declared where that name is, so that both have one declaration.
    private EntityModel Declared(EntityModel view) =>
        names is null
            ? view
            : view with
            {
                Properties = new EquatableArray<PropertyModel>([
                    .. view.Properties.Select(x =>
                        x with
                        {
                            NameLocation = DeclarationOf(x.Name, x.NameLocation),
                        }
                    ),
                ]),
                References = new EquatableArray<ReferenceModel>([
                    .. view.References.Select(x =>
                        x with
                        {
                            NameLocation = DeclarationOf(x.Name, x.NameLocation),
                        }
                    ),
                ]),
            };

    private LocationInfo? DeclarationOf(string member, LocationInfo? place)
    {
        if (place is null)
        {
            return null;
        }

        names!.Declare(place, member, NameKind.Member);

        return names.StartingAt(place.FilePath, place.TextSpan.Start)?.Declaration ?? place;
    }

    private IEnumerable<string> ColumnsOf(
        ViewMember member,
        CatalogEntity view,
        EntityCatalog catalog
    )
    {
        var naming = project.Settings.Naming;

        return member.Reference is { } reference
            ? catalog
                .ReferenceKeyOf(view, reference, naming)!
                .BoundParts.Select(x => x.Column.Column)
            : [EntityColumns.ValueColumn(member.Value!, naming)];
    }

    // What an entity with these members would be told: two columns of one name, and a member that C# has another of.
    private IEnumerable<DiagnosticInfo> ProblemsOfNames(
        EntityModel model,
        NamingConvention naming
    ) =>
        ColumnNameRules
            .Problems([model], project.Targets, naming, project.Settings.Database)
            .Concat(EntityMemberNames.Problems([model], project.Targets, naming));

    // The members that a projection names are planned as those of a shape, whose plan says what each of them is.
    private static QueryModel AsShape(QueryModel query) =>
        query.IsProjection
            ? query with
            {
                Body = query.Body with
                {
                    Select = query.Body.Select with
                    {
                        Projection = new EquatableArray<SelectedMember>([]),
                        Shape = new SelectShape(ShapePlanner.NodesOf(query)),
                    },
                },
            }
            : query;
}
