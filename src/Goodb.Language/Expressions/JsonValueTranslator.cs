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
    public Operand? Read(JsonValueExpression json)
    {
        if (scope.JsonReadRefusal is { } refusal)
        {
            scope.Report(DiagnosticDescriptors.JsonValueNotAllowedHere, json.Location, refusal);

            return null;
        }

        if (json.Keys.Count == 0)
        {
            return RefuseWithoutKeys(json);
        }

        if (scope.IsCollection(json.Document) || scope.IsValueCollection(json.Document))
        {
            scope.Report(
                DiagnosticDescriptors.JsonValueSourceNotJson,
                json.Location,
                "'as' only applies to a 'Json' member; a Map item already has its own type"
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
                $"'as' only applies to a keyed 'Json' member, not to a value of type '{document.TypeName}'"
            );

            return null;
        }

        if (ReadKeys(json.Keys) is not { } keys)
        {
            return null;
        }

        if (JsonValueTypes.TryGet(json.TypeName) is not { } targetType)
        {
            scope.Report(
                DiagnosticDescriptors.JsonValueUnsupportedType,
                json.TypeLocation,
                json.TypeName
            );

            return null;
        }

        return new Operand(new JsonValueExpr(document.Sql, keys, targetType), targetType)
        {
            Absence = Absence.Possible,
        };
    }

    /// <summary>
    /// Detects an un-cast key chain over a <c>Json</c> or <c>JsonText</c> receiver so it reports a JSON diagnostic
    /// rather than a generic Map refusal. Returns <see langword="true"/> when handled (error reported).
    /// </summary>
    public bool TryRefuseUncastItem(ItemExpression item)
    {
        var (root, keys) = UnwrapChain(item);

        if (scope.IsCollection(root) || scope.IsValueCollection(root))
        {
            return false;
        }

        var errorsBefore = scope.ErrorCount;
        var document = expressions.Translate(root, expected: null);

        if (document is null)
        {
            return scope.ErrorCount > errorsBefore;
        }

        if (document.Type == GoodbType.JsonText)
        {
            if (scope.JsonReadRefusal is { } refusal)
            {
                scope.Report(DiagnosticDescriptors.JsonValueNotAllowedHere, item.Location, refusal);
            }
            else
            {
                scope.Report(DiagnosticDescriptors.JsonTextNotReadableByKey, root.Location);
            }

            return true;
        }

        if (document.Type != GoodbType.Json)
        {
            return false;
        }

        if (scope.JsonReadRefusal is { } forbidden)
        {
            scope.Report(DiagnosticDescriptors.JsonValueNotAllowedHere, item.Location, forbidden);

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

    private Operand? RefuseWithoutKeys(JsonValueExpression json)
    {
        if (scope.IsCollection(json.Document) || scope.IsValueCollection(json.Document))
        {
            scope.Report(
                DiagnosticDescriptors.JsonValueSourceNotJson,
                json.Location,
                "'as' only applies to a keyed 'Json' member"
            );

            return null;
        }

        var document = expressions.Translate(json.Document, expected: null);

        if (document is null)
        {
            return null;
        }

        if (document.Type == GoodbType.JsonText)
        {
            scope.Report(DiagnosticDescriptors.JsonTextNotReadableByKey, json.Document.Location);

            return null;
        }

        var message =
            document.Type == GoodbType.Json
                ? $"write at least one key in brackets before 'as {json.TypeName}', such as 'doc[\"key\"] as {json.TypeName}'"
                : $"'as' only applies to a keyed 'Json' member, not to a value of type '{document.TypeName}'";

        scope.Report(DiagnosticDescriptors.JsonValueSourceNotJson, json.Location, message);

        return null;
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

    private static (Expression Root, List<Expression> Keys) UnwrapChain(ItemExpression item)
    {
        var keys = new List<Expression>();
        var current = (Expression)item;

        while (current is ItemExpression next)
        {
            keys.Add(next.Key);
            current = next.Receiver;
        }

        keys.Reverse();

        return (current, keys);
    }
}
