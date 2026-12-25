using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ConsoleAppFramework;

namespace Goodb.Tool.CommandLine;

/// <summary>Ends a command that threw with a message on standard error and an exit code that is not 0.</summary>
internal sealed class ReportFailures(ConsoleAppFilter next) : ConsoleAppFilter(next)
{
    public override async Task InvokeAsync(
        ConsoleAppContext context,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await Next.InvokeAsync(context, cancellationToken);
        }
        catch (CommandFailedException exception)
        {
            await Console.Error.WriteLineAsync(exception.Message);
            Environment.ExitCode = exception.ExitCode;
        }
        catch (JsonException exception)
        {
            await Console.Error.WriteLineAsync(
                "A migration file cannot be read: " + exception.Message
            );

            Environment.ExitCode = 1;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await Console.Error.WriteLineAsync(exception.Message);
            Environment.ExitCode = 1;
        }
    }
}
