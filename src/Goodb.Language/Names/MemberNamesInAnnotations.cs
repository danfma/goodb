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

            // Of 'reference.part' (040) both the reference and the named part of its target.
            foreach (var argument in targets)
            {
                // The function is said where it is read, as that of a unit is (101).
                if (argument.Call is { } call)
                {
                    foreach (var read in call.Arguments.OfType<NameExpression>())
                    {
                        said.MemberOf(entity, read.Location, read.Path);
                    }

                    continue;
                }

                var member = PartName.MemberOf(argument.Value);
                said.MemberOf(entity, argument.Location!, member);

                if (
                    argument.PartLocation is { } partLocation
                    && PartName.PartOf(argument.Value) is { } part
                )
                {
                    said.ReferencePartOf(entity, member, partLocation, part);
                }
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

                // Of a reference it is the member of its target (096), which is known once every file is read.
                if (name.Segments.Count > 1)
                {
                    var part = name.Segments[1];
                    said.PartInConditionOf(entity, name.Segments[0].Text, part.Location, part.Text);
                }

                foreach (var segment in name.Segments.Skip(2))
                {
                    said.Word(segment.Location, segment.Text, NameKind.BuiltinMember);
                }
            }
        }
    }
}
