using System.Collections.Generic;

namespace Goodb.Migrations.Authoring.Writing;

/// <summary>A member as a migration writes it (038).</summary>
/// <param name="Signature">Its name and its type, such as <c>note: String?</c>.</param>
/// <param name="Annotations">Those that follow its type.</param>
internal sealed record MemberText(string Signature, IReadOnlyList<string> Annotations);
