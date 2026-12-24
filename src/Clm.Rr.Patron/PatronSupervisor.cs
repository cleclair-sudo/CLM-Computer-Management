using System.ComponentModel;
using System.Diagnostics;

namespace Clm.Rr.Patron;

internal static class PatronSupervisor
{
    public const string ScreenMutex = @"Local\CLMRR.Patron.Screen";
    public const int ScreenAlreadyRunning = 2;

    public static void Run()
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
        {
            ReportFailure("The patron program path is unavailable.");
            return;
        }

        var quickExits = 0;
        while (true)
        {
            var elapsed = Stopwatch.StartNew();
            try
            {
                var start = new ProcessStartInfo(executable) { UseShellExecute = false };
                start.ArgumentList.Add("--screen");
                using var process = Process.Start(start)
                    ?? throw new InvalidOperationException("The patron screen could not be started.");
                process.WaitForExit();
                if (process.ExitCode == ScreenAlreadyRunning)
                {
                    WaitForScreen();
                    quickExits = 0;
                    continue;
                }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
                or IOException or UnauthorizedAccessException)
            {
                ReportFailure($"The patron screen could not be started: {ex.Message}");
                return;
            }

            quickExits = elapsed.Elapsed < TimeSpan.FromSeconds(10) ? quickExits + 1 : 0;
            if (quickExits >= 3)
            {
                ReportFailure("The patron screen closed repeatedly. Please ask staff for help.");
                return;
            }

            Thread.Sleep(TimeSpan.FromSeconds(1));
        }
    }

    private static void WaitForScreen()
    {
        Mutex screen;
        try
        {
            screen = Mutex.OpenExisting(ScreenMutex);
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return;
        }

        using (screen)
        {
            try
            {
                screen.WaitOne();
            }
            catch (AbandonedMutexException)
            {
            }

            screen.ReleaseMutex();
        }
    }

    private static void ReportFailure(string message)
    {
        Environment.ExitCode = 1;
        MessageBox.Show(message, "Public computer", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
