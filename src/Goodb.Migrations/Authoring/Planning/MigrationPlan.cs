using System.Collections.Generic;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>A migration as <c>create</c> writes it.</summary>
/// <param name="Text">Its text; empty when there is nothing to write.</param>
/// <param name="Unwritten">
/// The entities, as <c>module.Name</c>, whose change is left for a later <c>create</c>, as the text says; a module
/// whose database schema is not changed yet is there as <c>module.</c>.
/// </param>
internal sealed record MigrationPlan(string Text, IReadOnlySet<string> Unwritten);
