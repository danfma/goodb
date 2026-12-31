using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 097: completion for <c>@checked_at(commit)</c>.</summary>
public sealed class CompletionCheckedAtTests
{
    [Test]
    [Arguments("account: Account @|", true)]
    [Arguments("account: Account? @when_deleted(null) @|", true)]
    [Arguments("title: String @|", false)]
    [Arguments("accounts: Set<Account> @|", false)]
    public async Task It_is_offered_on_a_reference_alone(string member, bool isOffered)
    {
        var item = At(member).Items.FirstOrDefault(x => x.Label == "checked_at");

        await Assert.That(item?.Snippet).IsEqualTo(isOffered ? "checked_at($0)" : null);
    }

    [Test]
    [Arguments("account: Account @checked_at(|)", "commit")]
    [Arguments("account: Account @checked_at(commit, |)", "")]
    public async Task Commit_is_its_only_word(string member, string expected)
    {
        await Assert
            .That(string.Join(",", At(member).Items.Select(x => x.Label)))
            .IsEqualTo(expected);
    }

    private static CompletionList At(string member) =>
        Asked.At(
            $$"""
            module app

            entity Account { id: Int @primary }
            entity Contract { id: Int @primary; {{member}} }
            """
        );
}
