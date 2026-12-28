using TUnit.Assertions;
using TUnit.Assertions.Extensions;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A text that cannot be written as UTF-8, as one with half of a surrogate pair.</summary>
internal static class UnencodableText
{
    /// <summary>
    /// Asserts that the write is refused with an error of type <typeparamref name="TError"/>, which Npgsql 11 gives as
    /// the cause of an <see cref="InvalidCastException"/>.
    /// </summary>
    public static async Task IsRefusedAsync<TError>(Func<Task> write)
        where TError : Exception
    {
        var thrown = await Assert.That(write).Throws<Exception>();
        var error = thrown is InvalidCastException { InnerException: { } cause } ? cause : thrown;

        await Assert.That(error is TError).IsTrue().Because($"it was {thrown}");
    }
}
