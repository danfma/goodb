using System.Reflection;

namespace Goodb.Benchmarks.Verification;

/// <summary>
/// Runs every benchmark method once before anything is measured, and compares it with the baseline of its class: the
/// data a read returns, the rows a write leaves. Nothing is measured unless all agree.
/// </summary>
public static class EqualityCheck
{
    public static async Task<bool> PassesAsync(Assembly assembly)
    {
        var failures = new List<string>();
        var compared = 0;

        foreach (var type in BenchmarkCatalog.Operations(assembly))
        {
            foreach (var parameters in BenchmarkCatalog.Parameters(type))
            {
                compared += await CompareAsync(type, parameters, failures);
            }
        }

        foreach (var failure in failures)
        {
            Console.Error.WriteLine($"Equality check: {failure}");
        }

        Console.WriteLine($"Equality check: {compared} comparisons, {failures.Count} failed.");

        return compared > 0 && failures.Count == 0;
    }

    private static async Task<int> CompareAsync(
        Type type,
        (PropertyInfo Property, object Value)? parameter,
        List<string> failures
    )
    {
        var operation = BenchmarkCatalog.Create<IVerifiedOperation>(type, parameter);
        operation.IsVerifying = true;
        await operation.SetUpAsync();

        try
        {
            var name = parameter is { } p ? $"{type.Name}({p.Value})" : type.Name;
            var compared = 0;
            var methods = BenchmarkCatalog.Methods(type).ToList();

            for (var variant = 0; variant < operation.Variants; variant++)
            {
                operation.Use(variant);
                var baseline = methods[0].Name;

                var expected = await RunAsync(
                    operation,
                    methods[0],
                    $"{name}.{baseline}",
                    failures
                );

                foreach (var method in methods.Skip(1))
                {
                    var found = await RunAsync(
                        operation,
                        method,
                        $"{name}.{method.Name}",
                        failures
                    );

                    compared++;

                    if (found != expected)
                    {
                        failures.Add(
                            $"{name}.{method.Name} differs from the baseline:{Difference(found, expected)}"
                        );
                    }
                }
            }

            return compared;
        }
        finally
        {
            await operation.CleanUpAsync();
        }
    }

    private static async Task<string> RunAsync(
        IVerifiedOperation operation,
        MethodInfo method,
        string name,
        List<string> failures
    )
    {
        await operation.RewindAsync();

        return operation switch
        {
            IReadOperation read => await VerifyReadAsync(read, method, name, failures),
            IWriteOperation write => await VerifyWriteAsync(write, method, name, failures),
            _ => throw new InvalidOperationException(
                $"{operation.GetType().Name} must implement {nameof(IReadOperation)} or {nameof(IWriteOperation)}."
            ),
        };
    }

    private static async Task<string> VerifyReadAsync(
        IReadOperation operation,
        MethodInfo method,
        string name,
        List<string> failures
    )
    {
        var read = Canonical.Of(
            await BenchmarkCatalog.InvokeAsync(operation, method),
            operation.Shape
        );

        // Two libraries that find nothing would agree.
        if (read is "[]" or "null")
        {
            failures.Add($"{name} returned nothing.");
        }

        return read;
    }

    private static async Task<string> VerifyWriteAsync(
        IWriteOperation operation,
        MethodInfo method,
        string name,
        List<string> failures
    )
    {
        var before = await operation.DumpWrittenAsync();
        await BenchmarkCatalog.InvokeAsync(operation, method);
        var after = await operation.DumpWrittenAsync();

        if (after == before)
        {
            failures.Add($"{name} changed nothing.");
        }

        return after;
    }

    // The two texts from a little before the first character that differs.
    private static string Difference(string found, string expected)
    {
        var same = found.Zip(expected).TakeWhile(x => x.First == x.Second).Count();
        var from = Math.Max(0, same - 100);
        string At(string text) => text[from..Math.Min(text.Length, from + 300)];

        return $"\n  {At(found)}\n  {At(expected)}";
    }
}
