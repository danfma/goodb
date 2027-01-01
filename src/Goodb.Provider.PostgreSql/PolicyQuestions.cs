using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// The tables and views that statements read or write and that were not found to be held yet, each once and in the order
/// in which they are asked about.
/// </summary>
/// <param name="check">What is known of them, and how each is asked.</param>
internal sealed class PolicyQuestions(PolicyCheck check)
{
    private readonly List<Question> _questions = [];

    public int Count => _questions.Count;

    /// <summary>Whether the server found each of them held.</summary>
    public bool AreAnswered =>
        _questions.Count == 0
        || _questions[^1].Command is { StatementType: not StatementType.Unknown };

    /// <summary>Puts a question for each of them into the batch.</summary>
    public void AddTo(NpgsqlBatch batch)
    {
        for (var i = 0; i < _questions.Count; i++)
        {
            var question = _questions[i];

            var command = question.Table is { } table
                ? check.ConditionOf(table, i)
                : PolicyCheck.ConditionOf(question.View!, i);

            batch.BatchCommands.Add(command);
            _questions[i] = question with { Command = command };
        }
    }

    /// <summary>Keeps those that the server found held.</summary>
    public void KeepAnswers()
    {
        foreach (var (table, view, command) in _questions)
        {
            if (command is null or { StatementType: StatementType.Unknown })
            {
                return;
            }

            check.Keep(table, view);
        }
    }

    /// <summary>Asks about each alone, which says in full what is wrong with the first that is not held.</summary>
    /// <exception cref="InvalidOperationException">One is not held.</exception>
    public async ValueTask EnsureHeldAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        CancellationToken cancellationToken
    )
    {
        foreach (var (table, view, _) in _questions)
        {
            await check
                .EnsureHeldAsync(
                    connection,
                    transaction,
                    table is null ? [] : [table],
                    cancellationToken
                )
                .ConfigureAwait(false);

            await check
                .EnsureViewsHeldAsync(
                    connection,
                    transaction,
                    view is null ? [] : [view],
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }

    /// <summary>What statements need to be held, or null when all of it was found held.</summary>
    public static PolicyQuestions? Of(AdmittedStatement[] statements, PolicyCheck check)
    {
        var questions = default(PolicyQuestions);

        foreach (var statement in statements)
        {
            // By index, which makes no enumerator: mostly there is nothing to ask.
            var tables = statement.Prepared.PolicedTables;
            var views = statement.Prepared.PolicedViews;

            for (var j = 0; j < tables.Count; j++)
            {
                if (!check.IsHeld(tables[j]))
                {
                    (questions ??= new PolicyQuestions(check)).Add(tables[j]);
                }
            }

            for (var j = 0; j < views.Count; j++)
            {
                if (!check.IsHeld(views[j]))
                {
                    (questions ??= new PolicyQuestions(check)).Add(views[j]);
                }
            }
        }

        return questions;
    }

    /// <summary>Whether a failure of the batch is an answer that was no.</summary>
    public static bool IsRefusal(PostgresException failure) =>
        MarkedCondition.IsFailureOf(failure, PolicyCheck.Marker);

    private void Add(PolicedTable table)
    {
        if (!_questions.Exists(x => ReferenceEquals(x.Table, table)))
        {
            _questions.Add(new Question(table, View: null, Command: null));
        }
    }

    private void Add(string view)
    {
        if (!_questions.Exists(x => x.View == view))
        {
            _questions.Add(new Question(Table: null, view, Command: null));
        }
    }

    // One of a table and a view.
    private readonly record struct Question(
        PolicedTable? Table,
        string? View,
        NpgsqlBatchCommand? Command
    );
}
