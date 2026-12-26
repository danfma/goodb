using System.Text;
using Goodb.LanguageServer.Requests.SemanticTokens;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using TUnit.Core.Exceptions;

namespace Goodb.LanguageServer.Tests.Highlighting;

// Feature 039, second slice: the colors of the tokens are those of the tree-sitter queries.
public sealed class TokenStyleTests
{
    [Test]
    public async Task A_token_has_the_style_of_the_queries_but_where_the_list_says_why_not()
    {
        if (!HighlightQueries.IsInstalled())
        {
            // CI installs it, and must not pass without having compared.
            await Assert.That(Environment.GetEnvironmentVariable("CI")).IsNull();

            throw new SkipTestException("The tree-sitter CLI is not installed.");
        }

        var root = RepositoryProjects.Root;
        var styles = TokenStyles.Read(
            Path.Combine(root, "tooling/zed-goodbql/languages/goodbql/semantic_token_rules.json")
        );
        var projects = RepositoryProjects.All();
        var captures = await HighlightQueries.Capture(
            Path.Combine(root, "tooling/grammar/goodbql-tree-sitter"),
            projects.SelectMany(x => x).Select(x => x.Path)
        );

        var differences = new SortedSet<string>(StringComparer.Ordinal);
        var compared = 0;

        foreach (var files in projects)
        {
            var names = new NameIndex();
            ProjectCheck.Run(files, RepositoryProjects.Settings, names);

            foreach (var file in files)
            {
                var lines = file.Text.Split('\n');

                foreach (var name in names.Of(file.Path))
                {
                    if (TokenLegend.ClassOf(name) is not { } token)
                    {
                        continue;
                    }

                    var span = name.Location.TextSpan;
                    var written = file.Text.Substring(span.Start, span.Length);
                    var start = PlaceOf(file.Text, lines, span.Start);
                    var end = PlaceOf(file.Text, lines, span.Start + span.Length);
                    var style = styles.Of(token);
                    var query = captures[file.Path].GetValueOrDefault((start, end), "none");
                    compared++;

                    if (style != query)
                    {
                        differences.Add(
                            $"{Path.GetRelativePath(root, file.Path).Replace('\\', '/')} | {written} | {style} | {query}"
                        );
                    }
                }
            }
        }

        var listed = File.ReadAllLines(
                Path.Combine(root, "tests/Goodb.LanguageServer.Tests/Highlighting/differences.txt")
            )
            .Where(x => x.Length > 0 && x[0] != '#')
            .ToList();

        await Assert.That(compared).IsGreaterThan(2000);
        await Assert.That(string.Join("\n", differences.Except(listed))).IsEqualTo(string.Empty);
        await Assert.That(string.Join("\n", listed.Except(differences))).IsEqualTo(string.Empty);
    }

    private static Place PlaceOf(string text, string[] lines, int index)
    {
        var row = 0;
        var before = index;

        while (before > lines[row].Length)
        {
            before -= lines[row].Length + 1;
            row++;
        }

        return new Place(row, Encoding.UTF8.GetByteCount(text.AsSpan(index - before, before)));
    }
}
