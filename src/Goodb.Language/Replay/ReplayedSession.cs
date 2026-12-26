using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Replay;

/// <summary>A session value as the migrations declare it (041).</summary>
/// <param name="Declaration">What the last statement about it says.</param>
internal sealed record ReplayedSession(SessionDeclaration Declaration)
{
    public string Name => Declaration.Name;

    /// <summary>The value in a module of that name, whose name the setting follows without <c>@setting</c>.</summary>
    public SessionValueModel In(string module, string path) =>
        new(Name, Declaration.Type, Declaration.Setting ?? module + "." + Name, path);
}
