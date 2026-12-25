using System;
using System.Diagnostics;
using System.Reflection;

namespace Goodb.Tool.CompiledSchema;

/// <summary>
/// The version of a release, with its prerelease part: what tells one preview from the next, which the numbers of an
/// assembly do not. The commit it was built from, after <c>+</c>, is not part of it.
/// </summary>
internal readonly record struct ReleaseVersion
{
    private ReleaseVersion(string value) => Value = value;

    public string Value { get; }

    public static ReleaseVersion Of(Assembly assembly) =>
        From(
            assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion
        );

    /// <summary>Read from the file, without loading it.</summary>
    public static ReleaseVersion OfFile(string path) =>
        From(FileVersionInfo.GetVersionInfo(path).ProductVersion);

    public static implicit operator string(ReleaseVersion self) => self.Value;

    public override string ToString() => Value;

    private static ReleaseVersion From(string? informationalVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(informationalVersion);

        return new ReleaseVersion(informationalVersion.Split('+')[0]);
    }
}
