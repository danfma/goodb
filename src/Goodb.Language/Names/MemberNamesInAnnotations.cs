using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Names;

/// <summary>The members that the annotations of a declaration name: in the lists of keys, and in a <c>check</c>.</summary>
internal static class MemberNamesInAnnotations
{
    /// <param name="said">Where the names go, if anywhere.</param>
    /// <param name="annotations">The annotations of an entity, or of a member of it.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="isOfEntity">Whether they are the entity's own, whose arguments without a label are members.</param>
    public static void Say(
        ParserNames? said,
        IReadOnlyList<Annotation> annotations,
        string entity,
        bool isOfEntity
    )
    {
        if (said is null)
        {
            return;
        }

        foreach (var annotation in annotations)
        {
            var targets = isOfEntity
                ? annotation.Arguments.Where(x => x.Name is null && x.Location is not null)
                : [];

            // Of 'reference.part' (040) the reference, which is where the argument stands.
            foreach (var argument in targets)
            {
                said.MemberOf(entity, argument.Location!, PartName.MemberOf(argument.Value));
            }

            var included = isOfEntity
                ? annotation.Arguments.SelectMany(x =>
                    x.Name == AnnotationArguments.Include && x.Items.Count > 0 ? [.. x.Items]
                    : x.Name == AnnotationArguments.Include ? new[] { x }
                    : []
                )
                : [];

            foreach (var argument in included.Where(x => x.Location is not null))
            {
                said.MemberOf(entity, argument.Location!, argument.Value);
            }

            var names =
                annotation.Check?.DescendantsAndSelf().OfType<NameExpression>()
                ?? Enumerable.Empty<NameExpression>();

            foreach (var name in names)
            {
                said.MemberOf(entity, name.Segments[0].Location, name.Segments[0].Text);

                foreach (var segment in name.Segments.Skip(1))
                {
                    said.Word(segment.Location, segment.Text, NameKind.BuiltinMember);
                }
            }
        }
    }
}
