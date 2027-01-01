using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// Translates reading a typed optional value inside a <c>Json</c> document (<c>member["k1"]…["kn"] as Type</c>, 089)
/// and reports the diagnostics when keys, target type, receiver, or context do not match the rules.
/// </summary>
internal sealed class JsonValueTranslator(PredicateScope scope, PredicateTranslator expressions)
{
    /// <summary>What is refused where a definition or a migration reads a <c>Json</c>.</summary>
    public const string Reading = "Reading a value inside a 'Json'";

    public Operand? Read(JsonValueExpression json)
    {
        if (json.Keys.Count == 0)
        {
            return new ValueCastTranslator(scope, expressions).Cast(json);
        }

        if (scope.JsonReadRefusal is { } refusal)
        {
            scope.Report(
                DiagnosticDescriptors.JsonValueNotAllowedHere,
                json.Location,
                Reading,
                refusal
            );

            return null;
        }

        if (scope.IsCollection(json.Document) || scope.IsValueCollection(json.Document))
        {
            scope.Report(
                DiagnosticDescriptors.JsonValueSourceNotJson,
                json.Location,
                "'as' takes one value, not a collection; write the item of a map in parentheses, as in "
                    + $"'(map[key]) as {json.TypeName}'"
            );

            return null;
        }

        var document = expressions.Translate(json.Document, expected: null);

        if (document is null || scope.RefusesMissing(document, json.Document.Location))
        {
            return null;
        }

        if (document.Type == GoodbType.JsonText)
        {
            scope.Report(DiagnosticDescriptors.JsonTextNotReadableByKey, json.Document.Location);

            return null;
        }

        if (document.Type != GoodbType.Json)
        {
            scope.Report(
                DiagnosticDescriptors.JsonValueSourceNotJson,
                json.Location,
                $"only a 'Json' is read by its keys, not a value of type '{document.TypeName}'"
            );

            return null;
        }

        if (ReadKeys(json.Keys) is not { } keys)
        {
            return null;
        }

        if (JsonValueTypes.TryRead(json.TypeName) is not var (targetKind, targetType))
        {
            scope.Report(
                DiagnosticDescriptors.JsonValueUnsupportedType,
                json.TypeLocation,
                json.TypeName
            );

            return null;
        }

        return new Operand(
            new JsonValueExpr(document.Sql, keys, targetKind, targetType),
            targetType
        )
        {
            Absence = document.Absence.IsWritten ? Absence.Written : Absence.Possible,
        };
    }

    /// <summary>
    /// Detects an un-cast key chain over a <c>Json</c> or <c>JsonText</c> receiver without speculative translation so
    /// it reports a JSON diagnostic rather than a generic Map refusal.
    /// </summary>
    public bool TryRefuseUncastItem(ItemExpression item)
    {
        var (root, keys) = item.UnwrapChain();

        if (scope.JsonTypeOf(root) is not { } jsonType)
        {
            return false;
        }

        if (scope.JsonReadRefusal is { } refusal)
        {
            scope.Report(
                DiagnosticDescriptors.JsonValueNotAllowedHere,
                item.Location,
                Reading,
                refusal
            );

            return true;
        }

        if (jsonType == GoodbType.JsonText)
        {
            scope.Report(DiagnosticDescriptors.JsonTextNotReadableByKey, root.Location);

            return true;
        }

        foreach (var key in keys)
        {
            if (key is not LiteralExpression { Kind: LiteralKind.Text })
            {
                scope.Report(DiagnosticDescriptors.JsonValueKeyNotTextLiteral, key.Location);

                return true;
            }
        }

        scope.Report(DiagnosticDescriptors.JsonValueTypeRequired, item.Location);

        return true;
    }

    private EquatableArray<string>? ReadKeys(EquatableArray<Expression> expressionsOfKeys)
    {
        var keys = new string[expressionsOfKeys.Count];

        for (var i = 0; i < expressionsOfKeys.Count; i++)
        {
            if (expressionsOfKeys[i] is not LiteralExpression { Kind: LiteralKind.Text } literal)
            {
                scope.Report(
                    DiagnosticDescriptors.JsonValueKeyNotTextLiteral,
                    expressionsOfKeys[i].Location
                );

                return null;
            }

            keys[i] = literal.Text;
        }

        return new EquatableArray<string>(keys);
    }
}
