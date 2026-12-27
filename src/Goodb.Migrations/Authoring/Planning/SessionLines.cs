using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>The changes of the session values of one module (041).</summary>
/// <param name="module">Its name.</param>
/// <param name="before">Those that the migrations give.</param>
/// <param name="isRead">Whether a policy or a default that the migrations give reads the value of that name.</param>
internal sealed class SessionLines(
    string module,
    IReadOnlyList<SessionValueModel> before,
    System.Func<string, bool> isRead
)
{
    /// <summary>
    /// What takes the values to <paramref name="after"/>. A value that goes, or that changes while something reads it,
    /// is written as a comment for a person to decide, as a policy is that goes.
    /// </summary>
    public IEnumerable<ChangeLine> To(IReadOnlyList<SessionValueModel> after)
    {
        foreach (var value in after)
        {
            if (before.FirstOrDefault(x => x.Name == value.Name) is not { } old)
            {
                yield return new ChangeLine($"create {Declared(value)};");

                continue;
            }

            if (old.DslType == value.DslType && old.Setting == value.Setting)
            {
                continue;
            }

            var line = $"alter {Declared(value)};";

            yield return isRead(value.Name)
                ? new ChangeLine(
                    string.Empty,
                    [
                        $"A policy or a default reads 'session::{value.Name}', which the schema declares anew; decide,",
                        "then write:",
                        line,
                    ]
                )
                : new ChangeLine(line);
        }

        foreach (var value in before.Where(x => after.All(y => y.Name != x.Name)))
        {
            yield return new ChangeLine(
                string.Empty,
                isRead(value.Name)
                    ?
                    [
                        "The schema no longer declares this session value, which a policy or a default still reads.",
                        "After the change that ends that, write:",
                        $"drop session {value.Name};",
                    ]
                    :
                    [
                        "The schema no longer declares this session value. To remove it, write:",
                        $"drop session {value.Name};",
                    ]
            );
        }
    }

    private string Declared(SessionValueModel value)
    {
        var setting =
            value.Setting == module + "." + value.Name
                ? string.Empty
                : $" @{AnnotationCatalog.Setting}({GoodbqlText.Quoted(value.Setting)})";

        return $"session {value.Name}: {value.DslType}{setting}";
    }
}
