using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace HuayuanPreview.R2;

public partial class R2ShellView
{
    private readonly List<TrackRow> queueMatches = [];
    private int queueMatchIndex = -1;
    private string queueQuery = "";

    private void QueueQueryChanged(object? sender, TextChangedEventArgs e)
    {
        string query = QueueQuery.Text?.Trim() ?? "";
        QueueQueryClear.IsVisible = !string.IsNullOrEmpty(QueueQuery.Text);
        if (query == queueQuery) return;
        queueQuery = query;
        queueController?.SetSearching(query.Length > 0);
        RefreshQueueMatches(false);
    }

    private void RefreshQueueMatches(bool preserve)
    {
        var previous = queueMatchIndex >= 0 ? queueMatches[queueMatchIndex] : null;
        if (previous != null) previous.IsQueueMatch = false;
        queueMatches.Clear();
        queueMatchIndex = -1;
        if (queueQuery.Length > 0 && queueRows != null)
        {
            var terms = queueQuery.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            foreach (var row in queueRows)
            {
                if (!row.MatchesQueueTerms(terms)) continue;
                if (preserve && row.QueueId == previous?.QueueId) queueMatchIndex = queueMatches.Count;
                queueMatches.Add(row);
            }
        }
        if (queueMatchIndex < 0 && queueMatches.Count > 0) queueMatchIndex = 0;
        QueuePrevious.IsEnabled = QueueNext.IsEnabled = queueMatches.Count > 1;
        ShowQueueMatch();
    }

    private void ShowQueueMatch()
    {
        QueueMatchCount.Text = queueQuery.Length == 0 ? "" : queueMatchIndex < 0 ? "无匹配" :
            $"{queueMatchIndex + 1}/{queueMatches.Count}";
        if (queueMatchIndex < 0) return;
        var row = queueMatches[queueMatchIndex];
        row.IsQueueMatch = true;
        // Cancel pending scroll restoration, but leave selection, playback and drag indices intact.
        queueController?.CancelFollow();
        DrawerItems.ScrollIntoView(row);
    }

    private void StepQueueMatch(int step)
    {
        if (queueMatchIndex < 0) return;
        queueMatches[queueMatchIndex].IsQueueMatch = false;
        queueMatchIndex = (queueMatchIndex + step + queueMatches.Count) % queueMatches.Count;
        ShowQueueMatch();
    }

    private void ClearQueueQuery()
    {
        QueueQuery.Text = "";
        QueueQueryClear.IsVisible = false;
        queueQuery = "";
        queueController?.SetSearching(false);
        RefreshQueueMatches(false);
    }

    private void ClearQueueQueryClick(object? sender, RoutedEventArgs args)
    {
        ClearQueueQuery();
        QueueQuery.Focus();
    }

    private void QueuePreviousClick(object? sender, RoutedEventArgs args) => StepQueueMatch(-1);
    private void QueueNextClick(object? sender, RoutedEventArgs args) => StepQueueMatch(1);

    private void QueueQueryKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || args.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        StepQueueMatch(args.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
        args.Handled = true;
    }
}
