using System.Diagnostics;

namespace GoatDM.Setup;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Any(argument => argument.Equals("/uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            Uninstall();
            return;
        }

        Application.Run(new InstallerForm());
    }

    private static void Uninstall()
    {
        var keyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GoatDM";
        string installDirectory;
        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(keyPath))
        {
            installDirectory = key?.GetValue("InstallLocation") as string
                ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs",
                    "GoatDM");
        }

        var answer = MessageBox.Show(
            "Remove GoatDM from this computer? Your download history and settings will be kept.",
            "Uninstall GoatDM",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (answer != DialogResult.Yes)
            return;

        var startMenuDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft",
            "Windows",
            "Start Menu",
            "Programs",
            "GoatDM");
        var desktopShortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "GoatDM.lnk");
        if (Directory.Exists(startMenuDirectory))
            Directory.Delete(startMenuDirectory, true);
        if (File.Exists(desktopShortcut))
            File.Delete(desktopShortcut);
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(keyPath, false);
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\goatdm", false);

        var escapedPath = installDirectory.Replace("'", "''");
        var command = $"Start-Sleep -Seconds 2; Remove-Item -LiteralPath '{escapedPath}' -Recurse -Force";
        var encodedCommand = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command));
        Process.Start(new ProcessStartInfo(
            "powershell.exe",
            $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encodedCommand}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }
}
