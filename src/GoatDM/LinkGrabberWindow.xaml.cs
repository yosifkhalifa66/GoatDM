using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Windows;

namespace GoatDM;

public sealed partial class LinkGrabberWindow : Window
{
    private readonly ObservableCollection<GrabbedLinkEntry> _links = [];

    internal IReadOnlyList<string> SelectedLinks =>
        _links.Where(link => link.IsSelected).Select(link => link.Url).ToList();

    public LinkGrabberWindow()
    {
        InitializeComponent();
        LinksList.ItemsSource = _links;
        Loaded += (_, _) => PageUrlInput.Focus();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        ScanButton.IsEnabled = false;
        ResultSummary.Text = "Scanning the page…";
        try
        {
            var links = await PageLinkGrabber.FetchAsync(PageUrlInput.Text.Trim(), CancellationToken.None);
            _links.Clear();
            foreach (var link in links)
                _links.Add(new GrabbedLinkEntry(link));
            UpdateSummary();
            if (links.Count == 0)
                ResultSummary.Text = "No matching file links were found on that page.";
            else if (links.Count == 500)
                ResultSummary.Text = "Showing the first 500 matching links. Select the downloads to add.";
        }
        catch (Exception exception) when (exception is HttpRequestException
            or IOException
            or InvalidOperationException
            or UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            ResultSummary.Text = $"Could not scan this page: {exception.Message}";
        }
        finally
        {
            ScanButton.IsEnabled = true;
        }
    }

    private void Link_CheckedChanged(object sender, RoutedEventArgs e) => UpdateSummary();

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var link in _links)
            link.IsSelected = true;
        UpdateSummary();
    }

    private void UpdateSummary() =>
        ResultSummary.Text = $"{_links.Count(link => link.IsSelected)} of {_links.Count} links selected";

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedLinks.Count == 0)
        {
            MessageBox.Show(this, "Scan a page and select at least one file link first.",
                "No links selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }
}

internal sealed class GrabbedLinkEntry : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name { get; }
    public string Url { get; }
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

    public GrabbedLinkEntry(GrabbedLink link)
    {
        Name = link.Name;
        Url = link.Url;
    }
}
