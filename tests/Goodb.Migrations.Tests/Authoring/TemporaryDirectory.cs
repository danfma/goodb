using System;
using System.IO;
using System.Linq;

namespace Goodb.Migrations.Tests.Authoring;

// A directory of migrations of its own, gone with the test.
internal sealed class TemporaryDirectory : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "goodb_authoring_" + Guid.NewGuid().ToString("N")
    );

    public string Migrations => Path.Combine(_root, "migrations");

    public string[] Names =>
        Directory.Exists(Migrations)
            ?
            [
                .. Directory
                    .EnumerateFiles(Migrations)
                    .Select(x => Path.GetFileName(x))
                    .Order(StringComparer.Ordinal),
            ]
            : [];

    public string Text(string name) => File.ReadAllText(Path.Combine(Migrations, name));

    public void Put(string name, string text)
    {
        Directory.CreateDirectory(Migrations);
        File.WriteAllText(Path.Combine(Migrations, name), text);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
