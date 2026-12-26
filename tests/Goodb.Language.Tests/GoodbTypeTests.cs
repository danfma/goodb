using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

public sealed class GoodbTypeTests
{
    [Test]
    [Arguments("String")]
    [Arguments("Char")]
    [Arguments("Byte")]
    [Arguments("Short")]
    [Arguments("Int")]
    [Arguments("Long")]
    [Arguments("Float")]
    [Arguments("Double")]
    [Arguments("Decimal")]
    [Arguments("Bool")]
    [Arguments("Uuid")]
    [Arguments("DateTime")]
    [Arguments("LocalDateTime")]
    [Arguments("Date")]
    [Arguments("Time")]
    [Arguments("Bytes")]
    [Arguments("Json")]
    [Arguments("JsonText")]
    public async Task A_type_is_held_by_reference_where_its_CSharp_type_is_one(string name)
    {
        var isMapped = TypeMap.TryMap(name, out var clrType);

        await Assert.That(isMapped).IsTrue();

        await Assert
            .That(GoodbType.From(name).IsHeldByReference)
            .IsEqualTo(clrType is "string" or "byte[]");
    }
}
