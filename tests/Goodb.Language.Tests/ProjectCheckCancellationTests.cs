using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Views;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests;

// Feature 036: an editor asks at every key, and gives up on the answer to a text that is no longer there.
public sealed class ProjectCheckCancellationTests
{
    private static readonly ProjectFile App = new(
        "schema/app.goql",
        """
        module app

        entity User {
          id: Int @primary
        }

        query one() { from u in User select u }

        mutation remove(id: Int) { delete User u where u.id == id }
        """
    );

    private static readonly ProjectFile WithAView = new(
        "schema/app.goql",
        """
        module app

        entity User { id: Int @primary }

        view UserIds {
          from u in User
          select { u.id }
        }
        """
    );

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    public async Task A_run_that_is_given_up_before_it_starts_answers_nothing()
    {
        var given = new CancellationToken(canceled: true);

        await Assert
            .That(() => ProjectCheck.Run([App], Settings, given))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task A_run_that_is_given_up_while_it_reads_stops()
    {
        using var source = new CancellationTokenSource();
        var files = new CancelledOnceRead([App], source);

        await Assert
            .That(() => ProjectCheck.Run(files, Settings, source.Token))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task The_judges_look_between_units()
    {
        var names = ProjectNames.Resolve([FileDeclarations.Read(App.Path, App.Text)]);
        var parse = UnitParser.Parse(App.Path, App.Text, names.Of(App.Path).Module);
        var given = new CancellationToken(canceled: true);
        var entities = EntitiesWithViews.Of([], Settings);

        await Assert
            .That(() => QueryJudge.Judge(QueryFile.Of(App.Path, parse), entities, given))
            .Throws<OperationCanceledException>();

        await Assert
            .That(() => MutationJudge.Judge(CommandFile.Of(App.Path, parse), entities, given))
            .Throws<OperationCanceledException>();
    }

    // 099: a project may have many views, and each has a query to plan.
    [Test]
    public async Task The_queries_of_the_views_are_not_planned_for_who_gave_up()
    {
        var schema = ProjectCheck.Run([WithAView], Settings).Files[0].Schema;
        var given = new CancellationToken(canceled: true);

        await Assert
            .That(() => EntitiesWithViews.Of([schema], Settings, cancellationToken: given))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task The_entities_alone_plan_no_query_of_a_view()
    {
        var schema = ProjectCheck.Run([WithAView], Settings).Files[0].Schema;

        var gathered = ProjectEntities.Gathered([schema], Settings);
        var whole = EntitiesWithViews.Of([schema], Settings);

        await Assert.That(gathered.Views.Views).IsEmpty();
        await Assert.That(gathered.Meant("UserIds", "app")!.Model.LacksMembers).IsTrue();
        await Assert.That(whole.Views.Views.Count).IsEqualTo(1);
        await Assert.That(whole.Meant("UserIds", "app")!.Model.LacksMembers).IsFalse();
    }

    // The files of a project whose reader gives up as soon as it has the last of them.
    private sealed class CancelledOnceRead(
        IReadOnlyList<ProjectFile> files,
        CancellationTokenSource source
    ) : IReadOnlyList<ProjectFile>
    {
        public int Count => files.Count;

        public ProjectFile this[int index] => files[index];

        public IEnumerator<ProjectFile> GetEnumerator()
        {
            foreach (var file in files)
            {
                yield return file;
            }

            source.Cancel();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
