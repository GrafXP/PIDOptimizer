// PIDOptimizer — GPL-3.0-or-later. See LICENSE.

using System.Windows;

namespace PIDOptimizer.App;

/// <summary>Application entry point.</summary>
public partial class App : Application
{
    /// <summary>
    /// Log passed on the command line, opened once the window is up. Lets a log be opened from
    /// a shell, a shortcut, or by dropping a file onto the executable.
    /// </summary>
    public static string? StartupLogPath { get; private set; }

    /// <summary>View to select at startup, from <c>--view &lt;name&gt;</c>.</summary>
    public static string? StartupView { get; private set; }

    /// <summary>Tab to open at startup, from <c>--tab &lt;name&gt;</c>.</summary>
    public static string? StartupTab { get; private set; }

    /// <summary>Run the session comparison immediately, from <c>--compare</c>.</summary>
    public static bool CompareOnStartup { get; private set; }

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i].Equals("--view", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                StartupView = e.Args[++i];
            }
            else if (e.Args[i].Equals("--tab", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                StartupTab = e.Args[++i];
            }
            else if (e.Args[i].Equals("--compare", StringComparison.OrdinalIgnoreCase))
            {
                CompareOnStartup = true;
            }
            else if (!e.Args[i].StartsWith('-'))
            {
                StartupLogPath ??= e.Args[i];
            }
        }

        base.OnStartup(e);
    }
}
