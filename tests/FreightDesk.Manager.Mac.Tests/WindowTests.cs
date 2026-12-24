using System.Collections.ObjectModel;
using FreightDesk.Manager.Mac.App;
using Xunit;

namespace FreightDesk.Manager.Mac.Tests;

public class WindowTests
{
    [Theory]
    [InlineData("a b c", "a b c d", 1)] // new entries are added at the end
    [InlineData("a b c", "a b c", 0)]
    [InlineData("a b", "a c", 2)] // the last row's counter changed
    [InlineData("a b c", "b c d", 2)] // the oldest entry was dropped
    [InlineData("a b", "", 2)]
    [InlineData("", "a", 1)]
    public void The_log_list_changes_only_the_rows_that_differ(string before, string after, int changes)
    {
        static string[] Split(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = new ObservableCollection<string>(Split(before));
        var seen = 0;
        shown.CollectionChanged += (_, _) => seen++;

        Assert.True(LogsPage.Update(shown, [.. Split(after)]));

        Assert.Equal(Split(after), shown);
        Assert.Equal(changes, seen);
    }

    [Fact]
    public void The_log_list_is_replaced_when_most_of_it_differs()
    {
        var shown = new ObservableCollection<int>(Enumerable.Range(0, 1000));
        Assert.False(LogsPage.Update(shown, [5000]));
        Assert.Equal(1000, shown.Count);
    }
}
