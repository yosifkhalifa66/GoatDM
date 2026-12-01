using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;

namespace GoatDM;

public sealed partial class PlaylistReviewWindow : Window
{
    private readonly ObservableCollection<PlaylistReviewEntry> _entries;

    internal IReadOnlyList<PlaylistEntry> SelectedEntries =>
        _entries.Where(entry => entry.IsSelected).Select(entry => entry.Entry).ToList();

    internal MediaQualityPreset? SelectedPreset => PresetBox.SelectedItem as MediaQualityPreset;
    internal bool SubscribeToPlaylist => SubscribeCheck.IsChecked == true;
    internal int SubscriptionIntervalHours =>
        int.TryParse((SubscriptionIntervalBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString(), out var hours)
            ? hours
            : 6;

    internal PlaylistReviewWindow(
        PlaylistMediaInfo playlist,
        IReadOnlyList<MediaQualityPreset> presets,
        string? defaultPresetName,
        bool subscriptionAlreadyExists = false)
    {
        InitializeComponent();
        PlaylistTitle.Text = playlist.Title;
        _entries = new ObservableCollection<PlaylistReviewEntry>(
            playlist.Entries.Select(entry => new PlaylistReviewEntry(entry)));
        EntriesList.ItemsSource = _entries;
        PresetBox.ItemsSource = presets;
        PresetBox.SelectedItem = presets.FirstOrDefault(preset =>
            string.Equals(preset.Name, defaultPresetName, StringComparison.OrdinalIgnoreCase))
            ?? presets.FirstOrDefault();
        SubscriptionIntervalBox.SelectedIndex = 1;
        SubscribeCheck.IsChecked = subscriptionAlreadyExists;
        EntrySummary.Text = $"{_entries.Count} videos found · review and select what to add";
        UpdateSelectedCount();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var entry in _entries)
            entry.IsSelected = true;
        UpdateSelectedCount();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var entry in _entries)
            entry.IsSelected = false;
        UpdateSelectedCount();
    }

    private void Entry_CheckedChanged(object sender, RoutedEventArgs e) => UpdateSelectedCount();

    private void UpdateSelectedCount() =>
        SelectedCount.Text = $"{_entries.Count(entry => entry.IsSelected)} selected";

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEntries.Count == 0)
        {
            MessageBox.Show(this, "Select at least one video to add.", "No videos selected",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (SelectedPreset is null)
        {
            MessageBox.Show(this, "Choose a quality preset.", "Quality preset required",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

internal sealed class PlaylistReviewEntry : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public event PropertyChangedEventHandler? PropertyChanged;
    public PlaylistEntry Entry { get; }
    public string Title => Entry.Title;
    public string Url => Entry.Url;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public PlaylistReviewEntry(PlaylistEntry entry) => Entry = entry;
}
