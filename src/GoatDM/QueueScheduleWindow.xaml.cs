using System.Globalization;
using System.Windows;

namespace GoatDM;

public sealed partial class QueueScheduleWindow : Window
{
    internal DateTime ScheduledAt { get; private set; }

    public QueueScheduleWindow()
    {
        InitializeComponent();
        var suggested = DateTime.Now.AddMinutes(5);
        StartDate.SelectedDate = suggested.Date;
        StartTime.Text = suggested.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private void Schedule_Click(object sender, RoutedEventArgs e)
    {
        if (StartDate.SelectedDate is not DateTime date
            || !TimeSpan.TryParseExact(StartTime.Text.Trim(), "hh\\:mm", CultureInfo.InvariantCulture, out var time))
        {
            MessageBox.Show(this, "Enter a valid date and time in 24-hour HH:mm format.",
                "Schedule time is invalid", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        ScheduledAt = date.Date.Add(time);
        if (ScheduledAt <= DateTime.Now)
        {
            MessageBox.Show(this, "Choose a time in the future.", "Schedule time is invalid",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
