using System.Linq;
using System.Text.RegularExpressions;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;

namespace Goodb.SourceGeneration.Query;

// 087: the short form 'sum(c.orders.each.total)', whose query the parser made. What it may be is asked here, where the
// schema is known.
internal sealed partial class AggregatePlanner
{
    // The call to plan, or null after reporting why its 'each' is refused.
    private AggregateCallExpression? WithEachRead(AggregateCallExpression call)
    {
        if (call.EachPath is not { } path)
        {
            return TryRefuseEach(call) ? null : call;
        }

        // A member may be named 'each', and lead to a collection of values.
        if (scope.IsValueCollection(path))
        {
            ReportOnValueCollection(call);

            return null;
        }

        if (scope.IsCollection(path))
        {
            return call with { Argument = path, EachPath = null };
        }

        return TryAcceptShortForm(call, path) ? call : null;
    }

    private void ReportOnValueCollection(AggregateCallExpression call) =>
        scope.Report(
            DiagnosticDescriptors.AggregateOnValueCollection,
            call.Location,
            $"'{call.Name}' is not supported on a collection of values stored in a column; only 'count(…)' is"
        );

    private bool TryAcceptShortForm(AggregateCallExpression call, NameExpression path)
    {
        var last = path.Segments.Count - 2;

        if (scope.EachIn(path) is not { } each)
        {
            ReportNoCollection(call, path, last);

            return false;
        }

        // The member before a last 'each' has that name too.
        if (each > last)
        {
            ReportNoMember(call, path, each);

            return false;
        }

        if (each < last)
        {
            ReportSeveralMembers(call, path, each);

            return false;
        }

        foreach (var index in new[] { each, each + 1 })
        {
            if (path.Segments[index].IsConditional)
            {
                scope.Report(
                    DiagnosticDescriptors.NeedlessConditionalAccess,
                    path.Segments[index].Location,
                    path.Segments[index - 1].Text,
                    path.Segments[index].Text
                );

                return false;
            }
        }

        // The word stands where the alias of the long form does, and tells the same.
        context.Names?.Declare(
            path.Segments[each].Location,
            path.Segments[each].Text,
            NameKind.RowAlias
        );

        return true;
    }

    private bool TryRefuseEach(AggregateCallExpression call)
    {
        // The parser keeps the text only where the word is written.
        if (call.ArgumentText is not { } text)
        {
            return false;
        }

        if (EachOfRow(call.Argument.Unwrapped) is { } ofRow)
        {
            ReportNoCollection(call, ofRow, each: 1);

            return true;
        }

        var path = call
            .Argument.DescendantsAndSelf()
            .OfType<NameExpression>()
            .FirstOrDefault(x => scope.EachIn(x) is not null);

        if (path is null)
        {
            return false;
        }

        var each = scope.EachIn(path)!.Value;

        // No form with 'each' is right there, and only 'count' reads such a collection.
        if (call.Kind != AggregateKind.Count && scope.IsValueCollection(path.UpTo(each)))
        {
            ReportOnValueCollection(call);
        }
        else if (!AggregateFunctions.ShapeOf(call.Kind).AcceptsEach)
        {
            ReportNotTaken(call, path, each);
        }
        else if (each == path.Segments.Count - 1)
        {
            ReportNoMember(call, path, each);
        }
        else
        {
            ReportCalculation(call, path, each, text);
        }

        return true;
    }

    private void ReportNotTaken(AggregateCallExpression call, NameExpression path, int each)
    {
        var source = path.UpTo(each).Path;

        var instead =
            call.Kind == AggregateKind.All
                ? $"all(from {ItemName()} in {source} select …)"
                : $"{call.Name}({source})";

        scope.Report(
            DiagnosticDescriptors.EachOutsideAggregate,
            path.Segments[each].Location,
            $"'{call.Name}' does not take 'each'; write '{instead}'"
        );
    }

    private void ReportNoMember(AggregateCallExpression call, NameExpression path, int each) =>
        scope.Report(
            DiagnosticDescriptors.EachWithoutMember,
            path.Segments[each].Location,
            $"'{path.Path}' names no member; write the one to read after it, as in '{call.Name}({path.Path}.member)'"
        );

    private void ReportCalculation(
        AggregateCallExpression call,
        NameExpression path,
        int each,
        string text
    )
    {
        var item = ItemName();
        var source = path.UpTo(each).Path;

        // A text of the query is left as it is.
        var value = Regex.Replace(
            text,
            $@"""(?:\\[\s\S]|[^""\\])*""|(?<![\w.]){Regex.Escape($"{source}.{EachForm.Word}.")}",
            x => x.Value[0] == '"' ? x.Value : item + "."
        );

        // One query reads one collection.
        var isOfOne = call
            .Argument.DescendantsAndSelf()
            .OfType<NameExpression>()
            .All(x =>
                scope.EachIn(x) is not { } other
                || x.UpTo(other).Path == source
                    && !x.Segments[other].IsConditional
                    && LaterWords(x, other) == 0
            );

        var instead = isOfOne
            ? $"write '{call.Name}(from {item} in {source} select {value})'"
            : "write the long form, with a query for each collection";

        scope.Report(
            DiagnosticDescriptors.EachTakesOneMember,
            path.Segments[each].Location,
            $"exactly one member follows 'each', and nothing is computed of it there; {instead}"
        );
    }

    // 'sum(o.each.total)', where 'o' is a row that has no member of that name.
    private NameExpression? EachOfRow(Expression argument) =>
        argument is NameExpression { Segments.Count: 3 } path
        && path.Segments[1].Text == EachForm.Word
        && scope.Row(path.Segments[0].Text) is { } row
        && !row.Entity.Model.Properties.Any(x => x.Name == EachForm.Word)
        && !row.Entity.Model.References.Any(x => x.Name == EachForm.Word)
            ? path
            : null;

    private void ReportSeveralMembers(AggregateCallExpression call, NameExpression path, int each)
    {
        var item = ItemName();
        var source = path.UpTo(each).Path;
        var rest = string.Join(".", path.Segments.Skip(each + 1).Select(x => x.Text));

        // Right after the word, the second one can only be a member. The average of averages is not that of all the
        // items, so no query is shown for it.
        var instead =
            each == path.Segments.Count - 3
                ? $"write '{call.Name}(from {item} in {source} select {item}.{rest})'"
            : call.Kind == AggregateKind.Average ? "read one collection in each aggregate"
            : LaterWords(path, each) > 1 ? "write the long form, with a query for each collection"
            : $"write '{call.Name}(from {item} in {source} select {call.Name}({item}.{rest}))'";

        scope.Report(
            DiagnosticDescriptors.EachTakesOneMember,
            path.Segments[each].Location,
            $"exactly one member follows 'each', and no second 'each'; {instead}"
        );
    }

    // How many times after the first 'each' the word follows another collection, or null where that is not known.
    private int? LaterWords(NameExpression path, int each)
    {
        var segments = path.Segments;

        if (segments.Skip(each + 1).All(x => x.Text != EachForm.Word))
        {
            return 0;
        }

        if (scope.ItemsOf(path.UpTo(each)) is not { } items)
        {
            return null;
        }

        var words = 0;

        for (var i = each + 1; i < segments.Count; i++)
        {
            var name = segments[i].Text;
            var reference = items.Model.References.FirstOrDefault(x => x.Name == name);

            var isCollection =
                reference is { Kind: not ReferenceKind.Ref }
                || items.Model.PlaceOf(name) == CollectionStorage.Column;

            if (isCollection && i + 1 < segments.Count && segments[i + 1].Text == EachForm.Word)
            {
                words++;
                i++;
            }

            if (reference is null || context.Entities.Target(items, reference) is not { } next)
            {
                break;
            }

            items = next;
        }

        return words;
    }

    private void ReportNoCollection(AggregateCallExpression call, NameExpression path, int each)
    {
        var source = path.UpTo(each);
        var root = source.Segments[0];

        if (scope.ReportIfPreGroup(root))
        {
            return;
        }

        if (
            scope.Row(root.Text) is { } row
            && (
                !scope.CheckConditionalAccess(source.Segments, row)
                || ReportUnknownSegment(row.Entity, source.Segments)
            )
        )
        {
            return;
        }

        var item = ItemName();
        var member = path.Segments[path.Segments.Count - 1].Text;

        var isEntity =
            source.Segments.Count == 1
            && context.Entities.Find(root.Text, context.Module) is not null;

        var problem = isEntity
            ? $"'{root.Text}' is an entity; write '{call.Name}(from {item} in {root.Text} select {item}.{member})'"
            : $"'{source.Path}' is not a collection; 'each' follows a collection of a row, a 'let' that names one, or a group";

        scope.Report(
            DiagnosticDescriptors.EachOfNoCollection,
            path.Segments[each].Location,
            problem
        );
    }

    // A name for the row of a query that a message shows, which the query around it does not have.
    private string ItemName()
    {
        var name = "x";

        for (
            var i = 2;
            scope.Row(name) is not null
                || scope.Let(name) is not null
                || scope.Group(name) is not null
                || context.Query.Parameters.Any(x => x.Name == name);
            i++
        )
        {
            name = "x" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return name;
    }
}
