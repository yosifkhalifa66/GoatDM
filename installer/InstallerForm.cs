using System.Diagnostics;

namespace GoatDM.Setup;

internal sealed class InstallerForm : Form
{
    private readonly TextBox _folder = new()
    {
        Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "GoatDM"),
        ReadOnly = true,
        BorderStyle = BorderStyle.FixedSingle,
        BackColor = Color.FromArgb(33, 39, 51),
        ForeColor = Color.FromArgb(239, 242, 248),
        Font = new Font("Segoe UI", 9.5f),
        Location = new Point(28, 155),
        Size = new Size(420, 34)
    };

    private readonly Button _install = new()
    {
        Text = "Install GoatDM",
        FlatStyle = FlatStyle.Flat,
        BackColor = Color.FromArgb(109, 91, 255),
        ForeColor = Color.White,
        Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold),
        Location = new Point(358, 264),
        Size = new Size(130, 40),
        Cursor = Cursors.Hand
    };

    private readonly Label _status = new()
    {
        Text = "Installs for your Windows account. No administrator access required.",
        ForeColor = Color.FromArgb(151, 162, 180),
        AutoSize = true,
        Location = new Point(28, 202)
    };

    private readonly CheckBox _browserHandoff = new()
    {
        Text = "Enable optional browser handoff. GoatDM receives a page only when you choose “Send page to GoatDM” in the extension.",
        AutoSize = false,
        Size = new Size(460, 42),
        Location = new Point(28, 202),
        ForeColor = Color.FromArgb(190, 201, 191),
        Font = new Font("Segoe UI", 9f)
    };

    public InstallerForm()
    {
        Text = "GoatDM 1.0 Setup";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(520, 330);
        BackColor = Color.FromArgb(17, 20, 27);
        ForeColor = Color.FromArgb(239, 242, 248);
        Font = new Font("Segoe UI", 9.5f);

        var icon = new Label
        {
            Text = "G",
            Font = new Font("Segoe UI", 22, FontStyle.Bold),
            ForeColor = Color.White,
            BackColor = Color.FromArgb(109, 91, 255),
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(28, 28),
            Size = new Size(54, 54)
        };
        var title = new Label
        {
            Text = "Install GoatDM",
            Font = new Font("Segoe UI Semibold", 19, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(97, 30)
        };
        var subtitle = new Label
        {
            Text = "A lightweight download manager · media tools included",
            ForeColor = Color.FromArgb(151, 162, 180),
            AutoSize = true,
            Location = new Point(100, 66)
        };
        var locationLabel = new Label
        {
            Text = "INSTALL LOCATION",
            Font = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(151, 162, 180),
            AutoSize = true,
            Location = new Point(28, 126)
        };
        var browse = new Button
        {
            Text = "Browse",
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(33, 39, 51),
            ForeColor = Color.White,
            Location = new Point(458, 155),
            Size = new Size(62, 34),
            Cursor = Cursors.Hand
        };
        browse.Click += (_, _) => BrowseFolder();
        _install.Click += async (_, _) => await InstallAsync();
        using (var protocolKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\goatdm"))
            _browserHandoff.Checked = protocolKey is not null;
        _status.Location = new Point(28, 273);
        _install.FlatAppearance.BorderColor = Color.FromArgb(109, 91, 255);
        browse.FlatAppearance.BorderColor = Color.FromArgb(48, 56, 70);
        Controls.AddRange([icon, title, subtitle, locationLabel, _folder, browse, _browserHandoff, _status, _install]);
        AcceptButton = _install;
    }

    private static async Task InstallBrowserExtensionAsync(string installDirectory)
    {
        var files = new[]
        {
            "manifest.json",
            "background.js",
            "popup.html",
            "popup.js",
            "README.txt"
        };
        var directory = Path.Combine(installDirectory, "browser-extension");
        Directory.CreateDirectory(directory);
        foreach (var file in files)
        {
            using var source = typeof(InstallerForm).Assembly.GetManifestResourceStream(
                $"GoatDM.BrowserExtension.{file}")
                ?? throw new InvalidOperationException($"The browser extension file is missing: {file}");
            await using var target = new FileStream(
                Path.Combine(directory, file),
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                16 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await source.CopyToAsync(target);
        }
    }

    private static void ConfigureBrowserHandoff(string installDirectory, bool enabled)
    {
        const string protocolKeyPath = @"Software\Classes\goatdm";
        if (!enabled)
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(protocolKeyPath, false);
            return;
        }

        using var protocolKey = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(protocolKeyPath);
        protocolKey.SetValue("", "URL:GoatDM Protocol");
        protocolKey.SetValue("URL Protocol", "");
        using var iconKey = protocolKey.CreateSubKey("DefaultIcon");
        iconKey.SetValue("", $"\"{Path.Combine(installDirectory, "GoatDM.exe")}\",0");
        using var commandKey = protocolKey.CreateSubKey(@"shell\open\command");
        commandKey.SetValue("", $"\"{Path.Combine(installDirectory, "GoatDM.exe")}\" --url \"%1\"");
    }

    private void BrowseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose where GoatDM will be installed",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(_folder.Text)
                ? _folder.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _folder.Text = dialog.SelectedPath;
    }

    private async Task InstallAsync()
    {
        _install.Enabled = false;
        _status.Text = "Installing GoatDM…";
        try
        {
            var installDirectory = Path.GetFullPath(_folder.Text);
            Directory.CreateDirectory(installDirectory);
            using var application = typeof(InstallerForm).Assembly.GetManifestResourceStream("GoatDM.exe")
                ?? throw new InvalidOperationException("The application payload is missing from this setup package.");
            await using (var target = new FileStream(
                Path.Combine(installDirectory, "GoatDM.exe"),
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                128 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await application.CopyToAsync(target);
            }
            await InstallBrowserExtensionAsync(installDirectory);
            await InstallMediaToolsAsync(installDirectory);

            var setupPath = Environment.ProcessPath
                ?? throw new InvalidOperationException("Windows could not locate the setup executable.");
            var installedSetupPath = Path.Combine(installDirectory, "GoatDM-Setup.exe");
            if (!string.Equals(
                Path.GetFullPath(setupPath),
                Path.GetFullPath(installedSetupPath),
                StringComparison.OrdinalIgnoreCase))
                File.Copy(setupPath, installedSetupPath, true);
            CreateShortcut(installDirectory);
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GoatDM"))
            {
                key.SetValue("DisplayName", "GoatDM");
                key.SetValue("DisplayVersion", "1.0.0");
                key.SetValue("Publisher", "GoatDM");
                key.SetValue("InstallLocation", installDirectory);
                key.SetValue(
                    "UninstallString",
                    $"\"{Path.Combine(installDirectory, "GoatDM-Setup.exe")}\" /uninstall");
            }

            ConfigureBrowserHandoff(installDirectory, _browserHandoff.Checked);

            _status.Text = "Installation complete · launching GoatDM";
            Process.Start(new ProcessStartInfo(Path.Combine(installDirectory, "GoatDM.exe"))
            {
                UseShellExecute = true,
                WorkingDirectory = installDirectory
            });
            if (_browserHandoff.Checked)
            {
                MessageBox.Show(
                    this,
                    $"Browser handoff is enabled. To add the GoatDM button, open chrome://extensions or edge://extensions, turn on Developer mode, choose Load unpacked, and select:\n\n{Path.Combine(installDirectory, "browser-extension")}",
                    "Finish browser handoff setup",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or System.Runtime.InteropServices.COMException
            or System.Reflection.TargetInvocationException)
        {
            _status.Text = "Installation could not be completed.";
            _install.Enabled = true;
            MessageBox.Show(
                this,
                $"GoatDM could not be installed.\n\n{exception.Message}",
                "Setup failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private static async Task InstallMediaToolsAsync(string installDirectory)
    {
        var toolFiles = new[]
        {
            ("yt-dlp.exe", "GoatDM.Tools.yt-dlp.exe"),
            ("deno.exe", "GoatDM.Tools.deno.exe"),
            ("ffmpeg.exe", "GoatDM.Tools.ffmpeg.exe")
        };
        var checksums = ReadEmbeddedChecksums();
        var toolDirectory = Path.Combine(installDirectory, "tools");
        var stagingDirectory = Path.Combine(installDirectory, ".tools-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDirectory);
        try
        {
            foreach (var (fileName, resourceName) in toolFiles)
            {
                var destination = Path.Combine(stagingDirectory, fileName);
                using var source = typeof(InstallerForm).Assembly.GetManifestResourceStream(resourceName)
                    ?? throw new InvalidOperationException($"A required media tool is missing from this setup package: {fileName}");
                await using (var target = new FileStream(
                    destination,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    128 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await source.CopyToAsync(target);
                }

                if (!checksums.TryGetValue(fileName, out var expectedHash))
                    throw new InvalidOperationException($"The setup checksum is missing for {fileName}.");
                await using var verifyStream = File.OpenRead(destination);
                var actualHash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(verifyStream));
                if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"The bundled media tool failed SHA-256 verification: {fileName}.");
            }

            Directory.CreateDirectory(toolDirectory);
            foreach (var (fileName, _) in toolFiles)
                File.Move(Path.Combine(stagingDirectory, fileName), Path.Combine(toolDirectory, fileName), true);

            var licenseFiles = new[]
            {
                ("yt-dlp-LICENSE.txt", "GoatDM.Licenses.yt-dlp-LICENSE.txt"),
                ("Deno-LICENSE.txt", "GoatDM.Licenses.Deno-LICENSE.txt"),
                ("GPL-3.0.txt", "GoatDM.Licenses.GPL-3.0.txt"),
                ("FFmpeg-build-info.txt", "GoatDM.Licenses.FFmpeg-build-info.txt"),
                ("ffmpeg-source.tar.xz", "GoatDM.Licenses.ffmpeg-source.tar.xz")
            };
            var licenseDirectory = Path.Combine(installDirectory, "licenses");
            Directory.CreateDirectory(licenseDirectory);
            foreach (var (fileName, resourceName) in licenseFiles)
            {
                using var source = typeof(InstallerForm).Assembly.GetManifestResourceStream(resourceName)
                    ?? throw new InvalidOperationException($"A bundled third-party notice is missing: {fileName}");
                await using var target = new FileStream(
                    Path.Combine(licenseDirectory, fileName),
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    128 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await source.CopyToAsync(target);
            }
        }
        finally
        {
            if (Directory.Exists(stagingDirectory))
                Directory.Delete(stagingDirectory, true);
        }
    }

    private static Dictionary<string, string> ReadEmbeddedChecksums()
    {
        using var stream = typeof(InstallerForm).Assembly.GetManifestResourceStream(
            "GoatDM.Tools.SHA256SUMS.txt")
            ?? throw new InvalidOperationException("The media tool checksum manifest is missing from this setup package.");
        using var reader = new StreamReader(stream);
        var checksums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
        {
            var columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (columns.Length >= 2
                && columns[0].Length == 64
                && columns[0].All(Uri.IsHexDigit))
            {
                checksums[columns[^1].TrimStart('*')] = columns[0];
            }
        }

        return checksums;
    }

    private static void CreateShortcut(string installDirectory)
    {
        var startMenu = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft",
            "Windows",
            "Start Menu",
            "Programs",
            "GoatDM");
        Directory.CreateDirectory(startMenu);

        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("Windows Script Host is unavailable; the Start Menu shortcut could not be created.");
        var shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("Windows could not create the Start Menu shortcut.");
        try
        {
            dynamic shortcut = shellType.InvokeMember(
                "CreateShortcut",
                System.Reflection.BindingFlags.InvokeMethod,
                null,
                shell,
                [Path.Combine(startMenu, "GoatDM.lnk")])!;
            shortcut.TargetPath = Path.Combine(installDirectory, "GoatDM.exe");
            shortcut.WorkingDirectory = installDirectory;
            shortcut.Description = "GoatDM 1.0 Download Manager";
            shortcut.IconLocation = $"{shortcut.TargetPath},0";
            shortcut.Save();
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }
}
