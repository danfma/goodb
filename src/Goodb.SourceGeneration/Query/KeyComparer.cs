using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The C# that compares the elements of one <c>Set</c> by their key, and by nothing else (034).</summary>
internal static class KeyComparer
{
    private const string Comparer = "global::System.Collections.Generic.IEqualityComparer";

    private const string TupleOfOne = "global::System.ValueTuple.Create";

    // What 'HashCode.Combine' takes at once.
    private const int MostCombined = 8;

    public const string EqualityComparer = "global::System.Collections.Generic.EqualityComparer";

    /// <summary>
    /// The comparer of two elements of a type of the user (046), which may be a class or a struct: only lambdas take
    /// either without saying which. An element and its key are never null, whatever the type declares, which may be a
    /// nullable struct on the way to the key; the patterns let each be asked about it.
    /// </summary>
    public static string OfUserType(
        string recordType,
        string userType,
        IReadOnlyList<ElementKeyPath> key
    )
    {
        var values = key.SelectMany(ValuesOf).ToList();

        // A pattern takes each value out of what may be null without boxing it, and asks for no nullable warning.
        var equal = string.Join(
            " && ",
            values.Select(
                (x, i) =>
                    $"x is {Holding(x.Path, "a" + i)} && y is {Holding(x.Path, "b" + i)} && {SameHeld(x, i)}"
            )
        );

        var isWhole = string.Join(
            " && ",
            values.Select((x, i) => $"element is {Holding(x.Path, "h" + i)}")
        );

        var hash = $"{isWhole} ? {HashOf([.. values.Select((_, i) => "h" + i)])} : 0";

        var writer = new SourceWriter()
            .Line(
                $"private static readonly {EqualityComparer}<{userType}> {MethodScope.KeyComparerPrefix + recordType} ="
            )
            .Line($"    {EqualityComparer}<{userType}>.Create(")
            .Line($"        static (x, y) => {equal},")
            .Line($"        static element => {hash});");

        return writer.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// The expression of the one comparer: of the class of a record, or the field of a type of the user.
    /// </summary>
    public static string InstanceOf(KeyComparerPlan comparer) =>
        comparer.UserType is null
            ? MethodScope.KeyComparerPrefix + comparer.Record + ".Instance"
            : MethodScope.KeyComparerPrefix + comparer.Record;

    /// <summary>The class that compares two records of type <paramref name="recordType"/>, named after it.</summary>
    public static string Of(string recordType, IReadOnlyList<ElementKeyPath> key)
    {
        var name = MethodScope.KeyComparerPrefix + recordType;

        var values = key.SelectMany(ValuesOf).ToList();

        var equal = string.Join(" && ", values.Select(Same));

        var writer = new SourceWriter()
            .Open($"private sealed class {name} : {Comparer}<{recordType}>")
            .Line($"public static readonly {name} Instance = new();")
            .Line()
            .Line($"public bool Equals({recordType}? x, {recordType}? y) =>")
            .Line(
                $"    global::System.Object.ReferenceEquals(x, y) || (x is not null && y is not null && {equal});"
            )
            .Line()
            .Line(
                $"public int GetHashCode({recordType} element) => {HashOf([.. values.Select(x => "element." + x.Path)])};"
            )
            .Close();

        return writer.ToString().TrimEnd('\n');
    }

    // A reference of the key is compared by the key of its target, which the shape of a Set selects with it.
    private static IEnumerable<KeyValue> ValuesOf(ElementKeyPath path) =>
        path.TargetPaths.Count == 0
            ? [new KeyValue(Naming.ToPascalCase(path.Member), path.Types[0])]
            : path.TargetPaths.Zip(
                path.Types,
                (x, type) =>
                    new KeyValue(
                        string.Join(".", x.Prepend(path.Member).Select(Naming.ToPascalCase)),
                        type
                    )
            );

    // The 'Equals' of an enum, and of a struct whose 'IEquatable' is explicit, would box the other value (045). A struct
    // without the interface is boxed whatever compares it.
    private static string Same(KeyValue value) =>
        value.Type is { } type
            ? $"{EqualityComparer}<{type.TypeName}>.Default.Equals(x.{value.Path}, y.{value.Path})"
            : $"x.{value.Path}.Equals(y.{value.Path})";

    // As above, but the property of a type of 'into' may be of a type that the value converts to, which only C# knows: a
    // tuple of one compares what it holds with the comparer of that type, and takes the type from it.
    private static string SameHeld(KeyValue value, int index) =>
        value.Type is null
            ? $"a{index}.Equals(b{index})"
            : $"{TupleOfOne}(a{index}).Equals({TupleOfOne}(b{index}))";

    // The pattern that names what is at the end of a path, as '{ Owner: { Id: { } a0 } }'.
    private static string Holding(string path, string name)
    {
        var members = path.Split('.');
        var pattern = $"{{ {members[members.Length - 1]}: {{ }} {name} }}";

        for (var i = members.Length - 2; i >= 0; i--)
        {
            pattern = $"{{ {members[i]}: {pattern} }}";
        }

        return pattern;
    }

    private static string HashOf(IReadOnlyList<string> values)
    {
        if (values.Count == 1)
        {
            return values[0] + ".GetHashCode()";
        }

        var combined =
            values.Count <= MostCombined
                ? values
                : [.. values.Take(MostCombined - 1), HashOf([.. values.Skip(MostCombined - 1)])];

        return $"global::System.HashCode.Combine({string.Join(", ", combined)})";
    }

    // One value of a key: where an element holds it, and its C# type where that is one of the user.
    private readonly record struct KeyValue(string Path, CSharpType? Type);
}
