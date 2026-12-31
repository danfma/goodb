namespace Goodb.LanguageServer.Tests.Client;

/// <summary>A folder of its own with a project in it, which the test removes.</summary>
internal sealed class SampleProject : IDisposable
{
    public SampleProject(bool hasProjectFile = true)
    {
        Folder = Directory.CreateTempSubdirectory("goql").FullName;

        if (hasProjectFile)
        {
            Save(
                "Shop.csproj",
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases></PropertyGroup></Project>"
            );
        }
    }

    public string Folder { get; }

    public string PathOf(string name) => Path.Combine(Folder, name);

    public string UriOf(string name) => new Uri(PathOf(name)).AbsoluteUri;

    public void Save(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(name))!);
        File.WriteAllText(PathOf(name), text);
    }

    public void Delete(string name) => File.Delete(PathOf(name));

    public void DeleteFolder(string name) => Directory.Delete(PathOf(name), recursive: true);

    public void Dispose() => Directory.Delete(Folder, recursive: true);
}
