using System.ComponentModel;
using System.Diagnostics;

namespace Goodb.LanguageServer.Sessions;

/// <summary>
/// The process of the client. LSP asks the server to end with it: an editor that dies may leave the streams open.
/// </summary>
internal static class ClientProcess
{
    /// <summary>Calls <paramref name="ended"/> once the process is gone, at once when it is already.</summary>
    public static void WhenEnded(int id, Action ended)
    {
        var thread = new Thread(() =>
        {
            if (WaitForEnd(id))
            {
                ended();
            }
        })
        {
            IsBackground = true,
            Name = "Client",
        };

        thread.Start();
    }

    // Returns once it is gone. False for one that may not be waited for, as of another user: it is taken to stay, and
    // the end of the input still ends the server.
    private static bool WaitForEnd(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            process.WaitForExit();

            return true;
        }
        catch (ArgumentException)
        {
            // There is no such process.
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
