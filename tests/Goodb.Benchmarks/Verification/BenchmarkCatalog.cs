using System.Reflection;
using BenchmarkDotNet.Attributes;

namespace Goodb.Benchmarks.Verification;

/// <summary>The classes, methods and parameters of the benchmarks, for what runs them outside BenchmarkDotNet.</summary>
public static class BenchmarkCatalog
{
    public static IEnumerable<Type> Operations(Assembly assembly) =>
        assembly
            .GetTypes()
            .Where(x => !x.IsAbstract && x.IsAssignableTo(typeof(IVerifiedOperation)))
            .OrderBy(x => x.Name, StringComparer.Ordinal);

    /// <summary>The benchmark methods of a class, the baseline first.</summary>
    public static IEnumerable<MethodInfo> Methods(Type type) =>
        type.GetMethods()
            .Where(x => x.GetCustomAttribute<BenchmarkAttribute>() is not null)
            .OrderByDescending(x => x.GetCustomAttribute<BenchmarkAttribute>()!.Baseline)
            .ThenBy(x => x.MetadataToken);

    /// <summary>One entry per value of the <c>[Params]</c> property of a class (at most one), or one empty.</summary>
    public static IEnumerable<(PropertyInfo Property, object Value)?> Parameters(Type type)
    {
        var property = type.GetProperties()
            .SingleOrDefault(x => x.GetCustomAttribute<ParamsAttribute>() is not null);

        return property is null
            ? [null]
            : property
                .GetCustomAttribute<ParamsAttribute>()!
                .Values.Select(x => ((PropertyInfo, object)?)(property, x!));
    }

    public static T Create<T>(Type type, (PropertyInfo Property, object Value)? parameter)
    {
        var operation = (T)Activator.CreateInstance(type)!;
        parameter?.Property.SetValue(operation, parameter.Value.Value);

        return operation;
    }

    public static async Task<object?> InvokeAsync(object operation, MethodInfo method)
    {
        var task = (Task)method.Invoke(operation, null)!;
        await task;

        return task.GetType().GetProperty("Result")?.GetValue(task);
    }
}
