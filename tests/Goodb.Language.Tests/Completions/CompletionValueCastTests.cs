using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 092: completion of the type after <c>value as</c>.</summary>
public sealed class CompletionValueCastTests
{
    private const string Header = """
        module app

        scalar Mail extending String
        scalar Amount extending Int
        scalar Count extending Int

        entity Part {
          id: Uuid @primary
          number: Int
          amount: Amount
          other: Amount?
          count: Count
          code: String
          mail: Mail
          at: DateTime
        }

        """;

    [Test]
    [Arguments("p.number", "Amount,Count,Decimal,Double,Long,String")]
    [Arguments("p.id", "String")]
    [Arguments("p.at", "")]
    [Arguments("p.mail", "String")]
    [Arguments("(p.code as Mail)", "String")]
    [Arguments("p.code", "Bool,Byte,Date,Decimal,Double,Float,Int,Long,Mail,Short,Uuid")]
    [Arguments("(p.number as Long)", "Decimal,String")]
    [Arguments("(p.other ?? p.amount)", "Int")]
    [Arguments("(p.other ?? 0)", "Int")]
    [Arguments("(p.number > 0 ? 0 : p.amount)", "Int")]
    [Arguments("(p.number > 0 ? null : p.amount)", "Int")]
    [Arguments("(p.other ?? p.count)", "Amount,Count,Decimal,Double,Long,String")]
    [Arguments("(p.amount + 1)", "Amount,Count,Decimal,Double,Long,String")]
    public async Task Offers_the_types_that_the_value_may_be_cast_to(string value, string types)
    {
        var list = Asked.At(Header + $"query q() {{ from p in Part where {value} as | }}");

        await Assert
            .That(string.Join(",", list.Items.Select(x => x.Label).Order()))
            .IsEqualTo(types);
    }
}
