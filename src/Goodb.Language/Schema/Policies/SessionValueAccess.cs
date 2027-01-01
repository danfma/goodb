using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>A session value as generated code reads it (041).</summary>
/// <param name="Declared">The declaration.</param>
/// <param name="RecordType">The record of its module, in full.</param>
internal sealed record SessionValueAccess(SessionValueModel Declared, string RecordType)
{
    /// <summary>The property of the record that holds the value.</summary>
    public string Property => Naming.ToPascalCase(Declared.Name);

    /// <summary>What a statement binds of it.</summary>
    public SessionInput Input =>
        new(RecordType, Property, ConvertedValue.Of(Declared.CSharp, mayBeNull: false));

    /// <summary>
    /// The records that the policies of the table of an entity need (123), that of its own module first: one of each module whose
    /// values they read.
    /// </summary>
    /// <param name="settings">The settings of the project.</param>
    /// <param name="entity">The entity, or the table of a collection of one.</param>
    /// <param name="module">Its module.</param>
    /// <param name="seen">The session values as the module reads them.</param>
    public static IReadOnlyList<string> RecordsOf(
        ProjectSettings settings,
        EntityModel entity,
        string module,
        IReadOnlyList<SessionValueModel> seen
    ) =>
        [
            .. SessionReads
                .ModulesReadByPolicies(entity, module)
                .Select(x =>
                    Of(
                        settings,
                        x,
                        seen.First(y => y.Module == (x == module ? null : x))
                    ).RecordType
                ),
        ];

    public static SessionValueAccess Of(
        ProjectSettings settings,
        string module,
        SessionValueModel declared
    )
    {
        var record = new SessionRecord(module, declared.DeclaredIn);

        return new(declared, $"global::{record.NamespaceIn(settings)}.{record.Name}");
    }
}
