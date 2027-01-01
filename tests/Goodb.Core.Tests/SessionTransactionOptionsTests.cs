using System.Data;
using Goodb.Abstractions.Sessions;

namespace Goodb.Core.Tests;

/// <summary>What a transaction can be asked for (119), refused where it is written and not by the database.</summary>
public sealed class SessionTransactionOptionsTests
{
    [Test]
    [Arguments(IsolationLevel.Unspecified)]
    [Arguments(IsolationLevel.Chaos)]
    [Arguments(IsolationLevel.ReadUncommitted)]
    [Arguments(IsolationLevel.Snapshot)]
    [Arguments((IsolationLevel)0)]
    public async Task Another_level_is_refused_with_those_that_there_are(IsolationLevel level)
    {
        var refusal = await Assert
            .That(() => new SessionTransactionOptions { Isolation = level })
            .ThrowsExactly<ArgumentException>();

        await Assert
            .That(refusal!.Message)
            .Contains("ReadCommitted, RepeatableRead and Serializable");

        await Assert.That(refusal.Message).Contains($"'{level}'");
    }

    [Test]
    [Arguments(null)]
    [Arguments(IsolationLevel.ReadCommitted)]
    [Arguments(IsolationLevel.RepeatableRead)]
    [Arguments(IsolationLevel.Serializable)]
    public async Task The_three_levels_and_none_are_taken(IsolationLevel? level)
    {
        var options = new SessionTransactionOptions { Isolation = level };

        await Assert.That(options.Isolation).IsEqualTo(level);
        await Assert.That(options.IsReadOnly).IsFalse();
    }
}
