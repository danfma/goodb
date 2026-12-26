using Goodb.Tool.CompiledSchema;

namespace Goodb.Tool;

/// <summary>Which release of the tool runs, which the history of a database records.</summary>
internal static class ToolRelease
{
    public static ReleaseVersion Version { get; } = ReleaseVersion.Of(typeof(ToolRelease).Assembly);
}
