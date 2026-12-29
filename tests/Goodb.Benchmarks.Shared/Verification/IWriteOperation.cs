namespace Goodb.Benchmarks.Verification;

/// <summary>A verified write operation whose side effects are compared by dumping affected rows.</summary>
public interface IWriteOperation : IVerifiedOperation
{
    Task<string> DumpWrittenAsync();
}
