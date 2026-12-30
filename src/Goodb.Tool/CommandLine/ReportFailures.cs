using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ConsoleAppFramework;
using Goodb.Migrations.Applying;
using Goodb.Tool.Presentation;

namespace Goodb.Tool.CommandLine;

/// <summary>Ends a command that threw with a message on standard error and an exit code that is not 0.</summary>
internal sealed class ReportFailures(ConsoleAppFilter next) : ConsoleAppFilter(next)
{
    // What a shell gives a program that was interrupted.
    private const int Interrupted = 130;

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
            await Console.Error.WriteLineAsync(ProblemPresenter.Said(exception.Message));
            Environment.ExitCode = exception.ExitCode;
        }
        // It says what ran and stays of a migration without a transaction.
        catch (MigrationCanceledException exception)
        {
            await Console.Error.WriteLineAsync(ProblemPresenter.Said(exception.Message));
            Environment.ExitCode = Interrupted;
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("Cancelled.");
            Environment.ExitCode = Interrupted;
        }
        catch (Exception exception)
        {
            await Console.Error.WriteLineAsync(ProblemPresenter.Said(exception.Message));
            Environment.ExitCode = 1;
        }
    }
}
