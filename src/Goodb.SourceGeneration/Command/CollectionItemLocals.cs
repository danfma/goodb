using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// The locals of a method that hold the items of the collections with a table (048), one for each list that its
/// statements bind, read once however many statements and owners they are bound for.
/// </summary>
internal sealed class CollectionItemLocals(SourceWriter writer)
{
    public const string Enumerable = "global::System.Linq.Enumerable";

    private readonly Dictionary<ItemsBind, string> _names = [];
    private readonly HashSet<string> _guarded = [];

    /// <summary>The local of a list that was declared.</summary>
    public string Of(ItemsBind bind) => _names[bind];

    /// <summary>
    /// Declares, before any statement, what parameters give: a null item, a value that a converter refuses or an instant
    /// that is not UTC, or two keys that are stored as one, end the method before the row of an owner is written.
    /// </summary>
    public void DeclareOfParameters(PlannedMutation mutation)
    {
        var binds = mutation
            .Preceding.Select(x => x.Step)
            .Append(mutation.Terminal)
            .SelectMany(x => x.Collections)
            .SelectMany(x => x.Statements)
            .SelectMany(x => x.Binds)
            .OfType<ItemsBind>()
            .Where(x => x.Source is ParameterInput);

        foreach (var bind in binds)
        {
            GuardMissing(bind);

            if (!Declare(bind))
            {
                continue;
            }

            if (bind.Type.Name == "DateTime")
            {
                GuardInstants(bind);
            }

            if (bind.Limit is { } limit)
            {
                GuardPlaces(bind, limit);
            }

            if (bind is { List: ItemList.Keys, Type.Name: "DateTime" or "LocalDateTime" or "Time" })
            {
                GuardKeys(bind);
            }
        }
    }

    /// <summary>Declares the local of a list, where there is none yet; whether it did.</summary>
    public bool Declare(ItemsBind bind)
    {
        if (_names.ContainsKey(bind))
        {
            return false;
        }

        var name = $"{MethodScope.ReservedPrefix}items_{_names.Count}";
        _names.Add(bind, name);

        writer.Line($"var {name} = {ValuesOf(bind)};");

        return true;
    }

    // No item is missing, and a list of any type is looked at once, before the members of its items are read.
    private void GuardMissing(ItemsBind bind)
    {
        var input = (ParameterInput)bind.Source;

        if (bind.List == ItemList.One)
        {
            GuardOne(MethodScope.Identifier(input.Name));

            return;
        }

        var parameter = BoundExpression.Parameter(input);

        var items = bind.List switch
        {
            ItemList.Values => parameter,
            ItemList.MapValues => parameter + ".Values",
            _ => null,
        };

        if (items is null || !_guarded.Add(items))
        {
            return;
        }

        writer.Line($"global::System.ArgumentNullException.ThrowIfNull({parameter});");
        writer.Open($"foreach (var __value in {items})");
        writer.Open("if (__value is { })");
        writer.Line("continue;");
        writer.Close();
        writer.Line($"{ValueConversion.RefusedNull};");
        writer.Close();
    }

    // The parameter itself, not the member that a list is made of; a pattern, so that no value is boxed.
    private void GuardOne(string parameter)
    {
        if (!_guarded.Add(parameter))
        {
            return;
        }

        writer.Open($"if (!({parameter} is {{ }}))");

        writer.Line(
            $"throw new global::System.ArgumentNullException(nameof({parameter}), \"Goodb: no item is missing.\");"
        );

        writer.Close();
    }

    // Converting a wall clock refuses it by itself; a UTC instant is bound as it is.
    private void GuardInstants(ItemsBind bind)
    {
        writer.Open($"foreach (var __element in {_names[bind]})");

        var guard = bind.IsNullable
            ? $"if (__element is {{ }} __value) {{ {ValueConversion.Guard("DateTime", "__value")}; }}"
            : $"{ValueConversion.Guard("DateTime", "__element")};";

        writer.Line(guard);
        writer.Close();
    }

    // PostgreSQL would round what has more digits after the point than the column (079).
    private void GuardPlaces(ItemsBind bind, DecimalLimit limit)
    {
        var within = BoundExpression.Within("__element", limit, UnitWriter.SessionName);

        writer.Open($"foreach (var __element in {_names[bind]})");
        writer.Line($"_ = {within};");
        writer.Close();
    }

    // Two keys of one microsecond are one row: a database would refuse it, or keep the last of them without a word.
    private void GuardKeys(ItemsBind bind)
    {
        var keys = _names[bind];

        writer.Open(
            $"if (global::Goodb.Abstractions.Mapping.StoredSet.Distinct({keys}).Length != {keys}.Length)"
        );

        writer.Line(
            $"throw new global::System.ArgumentException(\"Goodb: Two keys of the map are stored as one, to the microsecond.\", nameof({MethodScope.Identifier(((ParameterInput)bind.Source).Name)}));"
        );

        writer.Close();
    }

    private static string ValuesOf(ItemsBind bind)
    {
        var type = BoundExpression.ClrTypeOf(bind.Type) + (bind.IsNullable ? "?" : string.Empty);

        if (bind.List == ItemList.One)
        {
            return $"new {type}[] {{ {BoundExpression.Single(bind.Source, bind.Type)} }}";
        }

        var parameter = BoundExpression.Parameter((ParameterInput)bind.Source);
        var member = bind.Member is { } name ? "." + name : string.Empty;

        var read = bind.List switch
        {
            ItemList.Keys => "x.Key",
            ItemList.MapValues => "x.Value" + member,
            _ => "x" + member,
        };

        // A member of a type of the user is converted as it is read, once (045).
        var bound = bind.CSharp is { } csharp
            ? ValueConversion.Bind(
                bind.Type.Name,
                read,
                new ConvertedValue(csharp, bind.IsNullable)
            )
            : ValueConversion.Bind(bind.Type.Name, read);

        // The values as they are, but for those of an item and of an entry, and those that are converted.
        return read == "x" && bind.Type.Name != "LocalDateTime"
            ? $"{Enumerable}.ToArray({parameter})"
            : $"{Enumerable}.ToArray({Enumerable}.Select({parameter}, static x => {bound}))";
    }
}
