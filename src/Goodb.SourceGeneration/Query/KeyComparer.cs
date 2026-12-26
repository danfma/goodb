using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Query;

/// <summary>The C# that compares the elements of one <c>Set</c> by their key, and by nothing else (034).</summary>
internal static class KeyComparer
{
    private const string Comparer = "global::System.Collections.Generic.IEqualityComparer";

    // What 'HashCode.Combine' takes at once.
    private const int MostCombined = 8;

    private const string EqualityComparer = "global::System.Collections.Generic.EqualityComparer";

    /// <summary>The field that holds the comparer of a type of the user, named after the record it stands for.</summary>
    public static string FieldOf(string recordType) => MethodScope.KeyComparerPrefix + recordType;

    /// <summary>
    /// The comparer of two elements of a type of the user (046), which may be a class or a struct: only lambdas take
    /// either without saying which. An element is never null; the patterns let a class be asked about null.
    /// </summary>
    public static string OfUserType(
        string recordType,
        string userType,
        IReadOnlyList<ElementKeyPath> key
    )
    {
        var paths = key.SelectMany(PropertiesOf).ToList();
        var equal = string.Join(" && ", paths.Select(x => $"a.{x}.Equals(b.{x})"));
        var hash = HashOf([.. paths.Select(x => "element." + x)]);

        var writer = new SourceWriter()
            .Line($"private static readonly {EqualityComparer}<{userType}> {FieldOf(recordType)} =")
            .Line($"    {EqualityComparer}<{userType}>.Create(")
            .Line($"        static (x, y) => x is {{ }} a && y is {{ }} b && {equal},")
            .Line($"        static element => {hash});");

        return writer.ToString().TrimEnd('\n');
    }

    /// <summary>The expression of the one instance of the class that compares records of a type.</summary>
    public static string InstanceOf(string recordType) =>
        MethodScope.KeyComparerPrefix + recordType + ".Instance";

    /// <summary>The class that compares two records of type <paramref name="recordType"/>, named after it.</summary>
    public static string Of(string recordType, IReadOnlyList<ElementKeyPath> key)
    {
        var name = MethodScope.KeyComparerPrefix + recordType;

        var paths = key.SelectMany(PropertiesOf).ToList();

        var equal = string.Join(" && ", paths.Select(x => $"x.{x}.Equals(y.{x})"));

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
                $"public int GetHashCode({recordType} element) => {HashOf([.. paths.Select(x => "element." + x)])};"
            )
            .Close();

        return writer.ToString().TrimEnd('\n');
    }

    // A reference of the key is compared by the key of its target, which the shape of a Set selects with it.
    private static IEnumerable<string> PropertiesOf(ElementKeyPath path) =>
        path.TargetPaths.Count == 0
            ? [Naming.ToPascalCase(path.Member)]
            : path.TargetPaths.Select(x =>
                string.Join(".", x.Prepend(path.Member).Select(Naming.ToPascalCase))
            );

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
}
