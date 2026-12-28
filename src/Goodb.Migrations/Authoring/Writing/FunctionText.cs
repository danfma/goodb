using System.Linq;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Writing;

/// <summary>A function of the database as a migration declares it (066), which is as a schema does.</summary>
internal static class FunctionText
{
    public static string Of(DatabaseFunction function) =>
        $"function {function.Name}{InDatabase(function)}";

    /// <summary>What the function is to the database, whatever name the schema gives it.</summary>
    public static string InDatabase(DatabaseFunction function)
    {
        var targets = function
            .Targets.OrderBy(x => x.Database?.Value, System.StringComparer.Ordinal)
            .Select(Target);

        return $"{Signature(function)} = {string.Join(", ", targets)}";
    }

    /// <summary>What a call of the function is held to: its parameters and its result.</summary>
    public static string Signature(DatabaseFunction function)
    {
        var parameters = function.Parameters.Select(x =>
            $"{x.Name}: {Type(x.DslType, x.TakesNull, x.ColumnType)}"
        );

        var result = Type(function.ResultType, function.ResultCanBeNull, function.ResultColumnType);

        return $"({string.Join(", ", parameters)}): {result}";
    }

    private static string Type(string dslType, bool isOptional, DatabaseColumnType? column)
    {
        var type = isOptional ? dslType + "?" : dslType;

        return column is { } named
            ? $"{type} @postgres::column_type({GoodbqlText.Quoted(named.Sql)})"
            : type;
    }

    private static string Target(FunctionTarget target)
    {
        var quoted = GoodbqlText.Quoted(target.Name.ToString());

        return target.Database is { } database ? $"{database.Value}::{quoted}" : quoted;
    }
}
