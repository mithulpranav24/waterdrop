using System.Diagnostics;

namespace WaterDrop.App.Helpers;

/// <summary>
/// Opens external URLs and local folders using the Windows shell.
/// </summary>
public static class ShellLaunchHelper
{
    public static void OpenUri(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return;
        }

        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
    }
}
