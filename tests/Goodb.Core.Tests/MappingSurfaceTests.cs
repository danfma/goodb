using System.ComponentModel;
using System.Reflection;
using Goodb.Abstractions.Mapping;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Core.Tests;

/// <summary>
/// What an application sees of how values are stored: what only generated code calls is kept out of its way, and how a
/// collection of values is written is not part of the surface at all (037).
/// </summary>
public sealed class MappingSurfaceTests
{
    [Test]
    public async Task What_only_generated_code_calls_is_hidden_from_completion()
    {
        var hidden = new[] { typeof(WallClockDateTime), typeof(StoredSet) }
            .SelectMany(x => x.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(x =>
                x.GetCustomAttribute<EditorBrowsableAttribute>()?.State
                == EditorBrowsableState.Never
            )
            .Select(Signature)
            .Order(StringComparer.Ordinal);

        await Assert
            .That(string.Join('\n', hidden))
            .IsEqualTo(
                """
                StoredSet.Distinct(IReadOnlyCollection`1<DateTime>)
                StoredSet.Distinct(IReadOnlyCollection`1<TimeOnly>)
                StoredSet.Distinct(IReadOnlyCollection`1<WallClockDateTime>)
                WallClockDateTime.From(IReadOnlyCollection`1<DateTime>)
                WallClockDateTime.FromKeys(IReadOnlyDictionary`2<DateTime,TValue>)
                WallClockDateTime.FromStored(DateTime[])
                WallClockDateTime.FromStored(Nullable`1<DateTime>)
                WallClockDateTime.FromStoredKeys(Dictionary`2<DateTime,TValue>)
                WallClockDateTime.FromStoredValues(Dictionary`2<TKey,DateTime>)
                WallClockDateTime.FromValues(IReadOnlyDictionary`2<TKey,DateTime>)
                """.ReplaceLineEndings("\n")
            );
    }

    [Test]
    public async Task What_holds_only_such_methods_is_hidden_too()
    {
        var state = typeof(StoredSet).GetCustomAttribute<EditorBrowsableAttribute>()?.State;

        await Assert.That(state).IsEqualTo(EditorBrowsableState.Never);
    }

    [Test]
    public async Task How_a_value_is_stored_is_not_public()
    {
        var exported = typeof(StoredSet)
            .Assembly.GetExportedTypes()
            .Where(x => x.Namespace == typeof(StoredSet).Namespace)
            .Select(x => x.Name)
            .Order(StringComparer.Ordinal);

        await Assert
            .That(string.Join(' ', exported))
            .IsEqualTo(
                "DecimalPlaces IDatabaseConverter`2 ITypeBindingRegistry ITypeBinding`1 StoredSet TimeZoneName UtcInstant WallClockDateTime"
            );
    }

    [Test]
    public async Task A_set_holds_once_what_is_one_value_as_stored()
    {
        var instant = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var time = new TimeOnly(10, 0);
        var wall = new DateTime(2000, 1, 1);

        await Assert.That(StoredSet.Distinct([instant, instant.AddTicks(1)]).Length).IsEqualTo(1);

        await Assert
            .That(StoredSet.Distinct([time, new TimeOnly(time.Ticks + 1)]).Single())
            .IsEqualTo(time);

        await Assert
            .That(StoredSet.Distinct(WallClockDateTime.From([wall, wall.AddTicks(1)])).Length)
            .IsEqualTo(1);
    }

    private static string Signature(MethodInfo method) =>
        $"{method.DeclaringType!.Name}.{method.Name}({string.Join(", ", method.GetParameters().Select(x => Name(x.ParameterType)))})";

    private static string Name(Type type) =>
        type.IsGenericType
            ? $"{type.Name}<{string.Join(",", type.GetGenericArguments().Select(Name))}>"
            : type.Name;
}
