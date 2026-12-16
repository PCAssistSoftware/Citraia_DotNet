using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CitraiaAvalonia.Controls;
using CitraiaAvalonia.ViewModels;

namespace CitraiaAvalonia.Views;

// Find in this chat: a small bar over the messages (Ctrl+F or the magnifier in the header). It marks every match, outlines
// the bubble that holds the current one, steps through them with Enter / Shift+Enter and says how many there are.
public partial class MainWindow
{
    private List<(ChatMessageViewModel Bubble, int Occurrence)> _findMatches = [];
    private int _findIndex = -1;
    private int _findRun;                                   // changes with every new search, so a late mark from an old one is dropped
    private readonly HashSet<ChatMessageViewModel> _findMarked = [];
    private DispatcherTimer? _findDebounce;

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            OpenFind();
        }
    }

    private void OnFindButtonClick(object? sender, RoutedEventArgs e)
    {
        if (FindBar.IsVisible) CloseFind(); else OpenFind();
    }

    private void OpenFind()
    {
        FindBar.IsVisible = true;
        FindBox.Focus();
        FindBox.SelectAll();
        if (!string.IsNullOrEmpty(FindBox.Text)) RunFind();
    }

    private void CloseFind()
    {
        FindBar.IsVisible = false;
        _findRun++;
        ClearFindMarks();
        _findMatches = [];
        _findIndex = -1;
        FindCount.Text = "";
    }

    // Typing: wait a moment after the last key, because every search redraws the bubbles it marks.
    private void OnFindTextChanged(object? sender, TextChangedEventArgs e)
    {
        _findDebounce?.Stop();
        _findDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _findDebounce.Tick += (_, _) =>
        {
            _findDebounce?.Stop();
            RunFind();
        };
        _findDebounce.Start();
    }

    private void OnFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            StepFind(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseFind();
        }
    }

    private void OnFindStepClick(object? sender, RoutedEventArgs e) =>
        StepFind((sender as Control)?.Tag as string == "prev" ? -1 : 1);

    private void OnFindCloseClick(object? sender, RoutedEventArgs e) => CloseFind();

    private void RunFind()
    {
        if (DataContext is not MainViewModel viewModel) return;
        var query = FindBox.Text ?? "";
        var run = ++_findRun;
        ClearFindMarks();
        _findMatches = ChatFind.FindAll(viewModel.Messages, query);
        if (_findMatches.Count == 0)
        {
            _findIndex = -1;
            FindCount.Text = query.Length == 0 ? "" : "No matches";
            return;
        }

        // Start at the first match that is on screen or below it, so a long chat does not jump to its very start.
        var viewTop = MessagesScroll.Offset.Y;
        var first = _findMatches.FindIndex(m => TopOf(m.Bubble) is { } top && top >= viewTop);
        _findIndex = first < 0 ? _findMatches.Count - 1 : first;

        // The bubbles are redrawn so that marks from an earlier search are gone; mark the new ones once they are laid out.
        foreach (var bubble in _findMatches.Select(m => m.Bubble).Distinct()) _findMarked.Add(bubble);
        DispatcherTimer.RunOnce(() =>
        {
            if (run != _findRun) return;
            foreach (var bubble in _findMarked)
                if (MessagesList.ContainerFromItem(bubble) is Control container) SearchMarker.Mark(container, [query], wordStartOnly: false);
        }, TimeSpan.FromMilliseconds(150));
        ShowFindMatch();
    }

    private void StepFind(int direction)
    {
        if (_findMatches.Count == 0)
        {
            RunFind();
            return;
        }
        _findIndex = (_findIndex + direction + _findMatches.Count) % _findMatches.Count;
        ShowFindMatch();
    }

    private void ShowFindMatch()
    {
        if (_findIndex < 0) return;
        var bubble = _findMatches[_findIndex].Bubble;
        FindCount.Text = $"{_findIndex + 1} of {_findMatches.Count}" + (_findMatches.Count >= ChatFind.MaxMatches ? "+" : "");
        foreach (var marked in _findMarked) marked.IsSearchMatch = marked == bubble;
        RevealBubble(bubble, null);
    }

    // Takes the marks off every bubble that has them: redrawing a bubble from its text drops everything added to it.
    private void ClearFindMarks()
    {
        foreach (var bubble in _findMarked)
        {
            bubble.IsSearchMatch = false;
            bubble.RefreshText();
        }
        _findMarked.Clear();
    }

    private double? TopOf(ChatMessageViewModel bubble) =>
        MessagesList.ContainerFromItem(bubble) is Control container && MessagesScroll.Content is Visual content
            ? container.TranslatePoint(new Point(0, 0), content)?.Y
            : null;
}
