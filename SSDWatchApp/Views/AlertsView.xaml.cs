using System.Windows;
using SSDWatch.Models;

namespace SSDWatch.Views;

public partial class AlertsView : System.Windows.Controls.UserControl
{
    public event EventHandler? RefreshRequested;
    public event EventHandler? ClearRequested;
    public event EventHandler? OpenLogDirRequested;

    public AlertsView()
    {
        InitializeComponent();
    }

    public void RenderAlerts(IReadOnlyList<AlertRecord> records)
    {
        AlertsDataGrid.ItemsSource = records;
        AlertCountBadgeText.Text = $"共 {records.Count} 条";
        EmptyStatePanel.Visibility = records.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
        => RefreshRequested?.Invoke(this, EventArgs.Empty);

    private void OpenDirButton_Click(object sender, RoutedEventArgs e)
        => OpenLogDirRequested?.Invoke(this, EventArgs.Empty);

    private void ClearButton_Click(object sender, RoutedEventArgs e)
        => ClearRequested?.Invoke(this, EventArgs.Empty);
}
