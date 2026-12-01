using System.Collections.ObjectModel;
using System.Windows;

namespace GoatDM;

public sealed partial class PlaylistSubscriptionsWindow : Window
{
    private readonly ObservableCollection<MediaSubscription> _subscriptions;

    internal IReadOnlyList<MediaSubscription> Subscriptions => _subscriptions.ToList();

    internal PlaylistSubscriptionsWindow(IReadOnlyList<MediaSubscription> subscriptions)
    {
        InitializeComponent();
        _subscriptions = new ObservableCollection<MediaSubscription>(subscriptions.Select(subscription => new MediaSubscription
        {
            Url = subscription.Url,
            PresetName = subscription.PresetName,
            IntervalHours = subscription.IntervalHours,
            LastCheckedUtc = subscription.LastCheckedUtc,
            IsEnabled = subscription.IsEnabled
        }));
        SubscriptionsList.ItemsSource = _subscriptions;
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is MediaSubscription subscription)
            _subscriptions.Remove(subscription);
    }

    private void Done_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
