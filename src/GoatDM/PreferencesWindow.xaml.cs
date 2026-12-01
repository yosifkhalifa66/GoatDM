using System.Windows;
using System.Windows.Controls;
using System.IO;
using Microsoft.Win32;

namespace GoatDM;

public sealed partial class PreferencesWindow : Window
{
    public string DownloadDirectory { get; private set; }
    public int MaxConcurrentDownloads { get; private set; }
    public int ConnectionsPerDownload { get; private set; }
    public int MaxMegabytesPerSecond { get; private set; }
    public int GlobalMaxMegabytesPerSecond { get; private set; }
    public string? DefaultQualityPresetName { get; private set; }

    internal PreferencesWindow(
        string downloadDirectory,
        int maxConcurrentDownloads,
        int connectionsPerDownload,
        int maxMegabytesPerSecond,
        int globalMaxMegabytesPerSecond,
        IReadOnlyList<MediaQualityPreset> presets,
        string? defaultQualityPresetName)
    {
        InitializeComponent();
        DownloadDirectory = downloadDirectory;
        MaxConcurrentDownloads = maxConcurrentDownloads;
        ConnectionsPerDownload = connectionsPerDownload;
        MaxMegabytesPerSecond = maxMegabytesPerSecond;
        GlobalMaxMegabytesPerSecond = globalMaxMegabytesPerSecond;
        FolderPath.Text = downloadDirectory;
        ConcurrencyBox.ItemsSource = new[] { 1, 2, 3 };
        ConcurrencyBox.SelectedItem = maxConcurrentDownloads;
        ConnectionsBox.ItemsSource = new[] { 1, 2, 4, 8 };
        ConnectionsBox.SelectedItem = connectionsPerDownload;
        RateLimitBox.SelectedItem = RateLimitBox.Items
            .Cast<ComboBoxItem>()
            .FirstOrDefault(option => int.TryParse(option.Tag?.ToString(), out var value)
                && value == maxMegabytesPerSecond);
        GlobalRateLimitBox.SelectedItem = GlobalRateLimitBox.Items
            .Cast<ComboBoxItem>()
            .FirstOrDefault(option => int.TryParse(option.Tag?.ToString(), out var value)
                && value == globalMaxMegabytesPerSecond);
        DefaultPresetBox.ItemsSource = presets;
        DefaultPresetBox.SelectedItem = presets.FirstOrDefault(preset =>
            string.Equals(preset.Name, defaultQualityPresetName, StringComparison.OrdinalIgnoreCase));
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose where GoatDM saves completed downloads",
            FolderName = Directory.Exists(DownloadDirectory)
                ? DownloadDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            DownloadDirectory = dialog.FolderName;
            FolderPath.Text = DownloadDirectory;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (ConcurrencyBox.SelectedItem is not int concurrency
            || ConnectionsBox.SelectedItem is not int connections
            || RateLimitBox.SelectedItem is not ComboBoxItem { Tag: string rateTag }
            || !int.TryParse(rateTag, out var maxRate)
            || GlobalRateLimitBox.SelectedItem is not ComboBoxItem { Tag: string globalRateTag }
            || !int.TryParse(globalRateTag, out var globalMaxRate))
        {
            MessageBox.Show(this, "Choose valid queue, connection, and speed settings.", "Queue setting required",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        MaxConcurrentDownloads = concurrency;
        ConnectionsPerDownload = connections;
        MaxMegabytesPerSecond = maxRate;
        GlobalMaxMegabytesPerSecond = globalMaxRate;
        DefaultQualityPresetName = (DefaultPresetBox.SelectedItem as MediaQualityPreset)?.Name;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
