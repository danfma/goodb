using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

/// <summary>Feature 106: the reason that is told of an expression which no index is over is the one that holds.</summary>
public sealed class IndexedExpressionRefusalTests
{
    private static readonly ColumnExpr Column = new(null, "flags", StoredType.Of("Int", null));

    [Test]
    public async Task What_reads_a_document_is_told_so() =>
        await Assert
            .That(
                IndexedExpression.RefusalOf(
                    new MapItemExpr(Column, new NullExpr(), GoodbType.Int),
                    RowValueHolder.Index
                )
            )
            .Contains("inside a document or a collection");

    // No body has these yet: one that comes to have them is told nothing of a document.
    [Test]
    public async Task What_reads_none_is_not()
    {
        foreach (
            var sql in new SqlExpr[]
            {
                new BitExpr(Column, BitOperator.And, Column),
                new ComplementExpr(Column),
                new UtcMidnightExpr(Column, 1),
            }
        )
        {
            var refusal = IndexedExpression.RefusalOf(sql, RowValueHolder.Index);

            await Assert.That(refusal).IsNotNull();
            await Assert.That(refusal!).DoesNotContain("document");
        }
    }
}
