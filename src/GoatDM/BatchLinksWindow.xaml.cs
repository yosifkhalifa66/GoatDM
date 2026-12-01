using System.Windows;
using System.Windows.Controls;

namespace GoatDM;

public sealed partial class BatchLinksWindow : Window
{
    public string Links => LinksInput.Text;

    public BatchLinksWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => LinksInput.Focus();
    }

    private void LinksInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        var count = LinksInput.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Length;
        LinkCount.Text = count == 0 ? "One link per line" : $"{count} link{(count == 1 ? "" : "s")} detected";
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(LinksInput.Text))
        {
            LinkCount.Text = "Paste at least one link first.";
            LinksInput.Focus();
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
