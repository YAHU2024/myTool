using System.Windows;
using System.Windows.Controls;
using QuickTranslate.Helpers;
using QuickTranslate.UI;
using Xunit;

namespace QuickTranslate.Tests;

public sealed class LogViewerWindowTests
{
    [Fact]
    public Task Preview_SwitchesAndFiltersOnlySyntheticRowsAcrossRefresh() =>
        StaDispatcher.RunAsync(() =>
        {
            var entries = new Dictionary<string, IReadOnlyList<LogEntry>>
            {
                ["sample"] = [Entry(LogLevel.Info, "preview.ready"), Entry(LogLevel.Error, "preview.failed")],
                ["empty"] = []
            };
            var window = new LogViewerWindow(new(), new(), entries);
            try
            {
                Assert.False(window.OpenDirectoryButton.IsEnabled);
                Assert.False(window.CleanupButton.IsEnabled);
                Assert.Equal(entries.Keys.ToArray(), window.LogFileComboBox.Items.Cast<string>().ToArray());
                Assert.Equal(2, window.EntriesListView.Items.Count);
                window.LevelComboBox.SelectedItem = LogLevel.Error;
                Assert.Same(entries["sample"][1], Assert.Single(window.EntriesListView.Items.Cast<LogEntry>()));
                window.SearchTextBox.Text = "READY";
                Assert.Empty(window.EntriesListView.Items);
                window.LevelComboBox.SelectedIndex = 0;
                Assert.Same(entries["sample"][0], Assert.Single(window.EntriesListView.Items.Cast<LogEntry>()));
                window.LogFileComboBox.SelectedIndex = 1;
                Assert.Empty(window.EntriesListView.Items);
                window.RefreshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(entries["sample"][0], Assert.Single(window.EntriesListView.Items.Cast<LogEntry>()));
                Assert.Contains("1/2", window.StatusTextBlock.Text);
            }
            finally
            {
                window.Close();
            }
            return Task.CompletedTask;
        });

    private static LogEntry Entry(LogLevel level, string name) =>
        new(DateTimeOffset.UnixEpoch, level, "synthetic", name, new Dictionary<string, object?>(), "");
}
