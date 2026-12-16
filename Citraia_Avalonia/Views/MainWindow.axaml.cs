using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CitraiaAvalonia.Controls;
using CitraiaAvalonia.Services;
using CitraiaAvalonia.ViewModels;

namespace CitraiaAvalonia.Views;

public partial class MainWindow : Window
{
    // Whether the message list should keep following new content as it
    // arrives (a new message, or a reply streaming in). Starts true so a
    // freshly-opened/just-loaded session lands scrolled to its newest
    // message; flips to false the moment the user scrolls away to reread
    // something, so auto-scroll doesn't fight a deliberate scroll-up, and
    // flips back to true on its own once they scroll back near the bottom.
    private bool _autoScrollToBottom = true;

    public MainWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
        AddHandler(InputElement.KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel); // Ctrl+F
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel viewModel) viewModel.ScrollToMessageRequested += OnScrollToMessage;
        };
    }

    // A row of the search results was clicked: its chat is open by now (selecting a row loads it), so ask for the jump to
    // the message that matched. Done here and not when the chat loads so that clicking the chat that is already open works too.
    private void OnSidebarTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || e.Source is not Visual source) return;
        if (source.FindAncestorOfType<Button>() is not null) return; // the row's own menu button
        if ((source as StyledElement)?.DataContext is ChatSessionSummary session) viewModel.JumpToMatch(session);
    }

    // Scrolls the message list so the bubble is in the middle, glows it for a moment and marks the typed words in it. The
    // list is laid out as the chat opens, so it looks for the bubble a few times, and places it a second time once the
    // Markdown inside the bubbles above it has settled.
    private void OnScrollToMessage(ChatMessageViewModel bubble, string[] words)
    {
        RevealBubble(bubble, container =>
        {
            SearchMarker.Mark(container, words);
            bubble.IsSearchMatch = true;
            DispatcherTimer.RunOnce(() => bubble.IsSearchMatch = false, TimeSpan.FromMilliseconds(2500));
        });
    }

    // Puts a bubble in the middle of the list and then runs `shown` on it. The bubble is looked for a few times because the
    // list is laid out as a chat opens, and it is placed a second time once the Markdown in the bubbles above it has settled.
    private void RevealBubble(ChatMessageViewModel bubble, Action<Control>? shown)
    {
        _autoScrollToBottom = false; // do not let a freshly opened chat pull the view back to the newest message
        var tries = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            tries++;
            if (MessagesList.ContainerFromItem(bubble) is Control container && container.Bounds.Height > 0 && MessagesScroll.Extent.Height > 0)
            {
                timer.Stop();
                PlaceInMiddle(container);
                shown?.Invoke(container);
                DispatcherTimer.RunOnce(() => PlaceInMiddle(container), TimeSpan.FromMilliseconds(400));
            }
            else if (tries >= 20) timer.Stop();
        };
        timer.Start();
    }

    private void PlaceInMiddle(Control container)
    {
        if (MessagesScroll.Content is not Visual content || container.TranslatePoint(new Point(0, 0), content) is not { } top) return;
        _autoScrollToBottom = false;
        var y = Math.Max(0, top.Y - (MessagesScroll.Viewport.Height - container.Bounds.Height) / 2);
        MessagesScroll.Offset = new Vector(0, y);
    }

    // Context-usage breakdown popup - a hoverable Border, not a click
    // target, since this is a glanceable hover detail rather than
    // something to navigate into. RefreshContextBreakdownAsync's own
    // IsContextBreakdownLoading guard covers the mouse re-entering before a
    // previous refresh finished.
    private async void OnContextUsageAnchorPointerEntered(object? sender, PointerEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel) return;
        viewModel.IsContextBreakdownOpen = true;
        await viewModel.RefreshContextBreakdownAsync();
    }

    private void OnContextUsageAnchorPointerExited(object? sender, PointerEventArgs e)
    {
        if (DataContext is MainViewModel viewModel) viewModel.IsContextBreakdownOpen = false;
    }

    // Avalonia's ScrollViewer doesn't follow growing content on its own the
    // way a terminal or chat app usually does - this reacts to the SAME
    // ScrollChanged event for both "a new message was added" and "the
    // current reply is still streaming in" (both grow the scrollable
    // extent), rather than needing two separate hooks.
    private void OnMessagesScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer scrollViewer) return;

        if (e.ExtentDelta.Y > 0 && _autoScrollToBottom)
        {
            scrollViewer.ScrollToEnd();
        }

        var distanceFromBottom = scrollViewer.Extent.Height - (scrollViewer.Offset.Y + scrollViewer.Viewport.Height);
        _autoScrollToBottom = distanceFromBottom < 40;
        // (the first scroll event can arrive while the window is still loading, before the button exists)
        if (ScrollToBottomButton is { } scrollDown) scrollDown.IsVisible = distanceFromBottom > 300; // only when well above the newest message
    }

    private void OnScrollToBottomClick(object? sender, RoutedEventArgs e)
    {
        _autoScrollToBottom = true;
        MessagesScroll.ScrollToEnd();
    }

    // Avalonia's equivalent of WPF's Window.Loaded - fires once the window
    // is actually shown, which is when InitializeAsync's real Lemonade
    // calls (list models, check health, resume last chat) should run, not
    // the constructor.
    // Pane limits (the same ranges as the Blazor port's drag handles) and persistence.
    private const double SidebarMin = 200, SidebarMax = 560, RightPanelMin = 220, RightPanelMax = 520;

    private void ApplyPaneWidths()
    {
        var columns = RootGrid.ColumnDefinitions;
        columns[0].MinWidth = SidebarMin;
        columns[0].MaxWidth = SidebarMax;
        columns[4].MinWidth = RightPanelMin;
        columns[4].MaxWidth = RightPanelMax;
        if (DataContext is MainViewModel viewModel)
        {
            var (sidebar, rightPanel) = viewModel.SavedPaneWidths;
            if (sidebar > 0) columns[0].Width = new GridLength(Math.Clamp(sidebar, SidebarMin, SidebarMax));
            if (rightPanel > 0) columns[4].Width = new GridLength(Math.Clamp(rightPanel, RightPanelMin, RightPanelMax));
        }
    }

    private void OnSplitterDragCompleted(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel) return;
        viewModel.SavePaneWidths(RootGrid.ColumnDefinitions[0].ActualWidth, RootGrid.ColumnDefinitions[4].ActualWidth);
    }

    // Test hooks for screenshots (env vars, harmless in normal use):
    //   CITRAIA_MODEL=id     selects (and waits for the load of) that model first;
    //   CITRAIA_SEND="text"  starts a new chat, sends that message shortly after startup and waits for the reply to finish;
    //   CITRAIA_OPEN=settings|logs|system|tools|model|context|filewrite  then opens that window.
    private async Task RunTestHooksAsync(MainViewModel viewModel)
    {
        if (Environment.GetEnvironmentVariable("CITRAIA_MODEL") is { Length: > 0 } model)
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            viewModel.SelectedModel = model;
            await Task.Delay(TimeSpan.FromSeconds(3));
            for (var i = 0; i < 240 && viewModel.IsModelLoading; i++) await Task.Delay(500);
        }

        if (Environment.GetEnvironmentVariable("CITRAIA_SEND") is { Length: > 0 } text)
        {
            await Task.Delay(TimeSpan.FromSeconds(4));
            viewModel.NewChatCommand.Execute(null);
            viewModel.InputText = text;
            viewModel.SendCommand.Execute(null);
            await Task.Delay(TimeSpan.FromSeconds(2));
            for (var i = 0; i < 180 && viewModel.IsBusy; i++) await Task.Delay(500);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        switch (Environment.GetEnvironmentVariable("CITRAIA_OPEN"))
        {
            case "settings": viewModel.OpenSettingsCommand.Execute(null); break;
            case "logs": viewModel.OpenLogViewerCommand.Execute(null); break;
            case "system": viewModel.OpenSystemPromptCommand.Execute(null); break;
            case "tools": viewModel.OpenToolsSentCommand.Execute(null); break;
            case "model": viewModel.OpenModelDetailsCommand.Execute(null); break;
            case "context": viewModel.OpenTurnContextCommand.Execute(null); break;
            case "filewrite":
                new FileWriteApprovalDialog("C:/Users/demo/Citraia/data/Workspace/meeting-notes.txt".Replace('/', Path.DirectorySeparatorChar),
                    "Meeting notes - 2 October" + Environment.NewLine + "- Q3 budget approved" + Environment.NewLine + "- Hiring freeze lifted for two roles" + Environment.NewLine + "- Launch moved to 14 November").Show();
                break;
        }
    }

    // --- The assistant's cat (see AvatarBrain) ---------------------------------------------------------------------
    // A web page (Avatar/holo-cat.html) in a NativeWebView: WebView2 on Windows, WKWebView on macOS, WebKit on Linux.

    private NativeWebView? _avatarView;
    private bool _avatarPageReady;

    /// <summary>Show, hide or move the cat, or load another one, to match Settings.</summary>
    private void ShowAvatar()
    {
        if (DataContext is not MainViewModel viewModel) return;
        var host = viewModel.AvatarOnRight ? AvatarHostRight : AvatarHostLeft;
        var other = viewModel.AvatarOnRight ? AvatarHostLeft : AvatarHostRight;
        other.Child = null;
        other.IsVisible = false;
        if (!viewModel.AvatarEnabled)
        {
            host.Child = null;
            host.IsVisible = false;
            _avatarView = null;
            return;
        }
        if (_avatarView is null || host.Child != _avatarView)
        {
            // A native view cannot simply be moved between panels, so the other side gets a new one.
            _avatarView = new NativeWebView();
            _avatarView.NavigationCompleted += OnAvatarPageLoaded;
            host.Child = _avatarView;
        }
        host.IsVisible = true;
        _avatarPageReady = false;
        _avatarView.Source = AvatarBrain.PageUrl(viewModel.AvatarCat, viewModel.AvatarStyle);
    }

    private void OnAvatarPageLoaded(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess || sender != _avatarView || DataContext is not MainViewModel viewModel) return;
        _avatarPageReady = true;
        viewModel.AvatarPageLoaded();
    }

    private async void OnAvatarMessage(string json)
    {
        if (_avatarView is null || !_avatarPageReady) return;
        try { await _avatarView.InvokeScript($"window.postMessage({json}, '*')"); }
        catch (Exception) { /* the page is reloading or closing: the next message or the reload's Resend catches up */ }
    }

    // The cat fills the panel's width at a 10:9 shape, between 200 and 360 pixels tall (as in the other editions).
    private static void SizeAvatarHost(Border host)
    {
        var height = Math.Clamp(host.Bounds.Width * 0.9, 200, 360);
        if (double.IsNaN(host.Height) || Math.Abs(host.Height - height) > 0.5) host.Height = height; // NaN = not set yet
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        ApplyPaneWidths();

        foreach (var host in new[] { AvatarHostLeft, AvatarHostRight })
        {
            host.PropertyChanged += (_, change) => { if (change.Property == BoundsProperty) SizeAvatarHost(host); };
        }
        if (DataContext is MainViewModel avatarViewModel)
        {
            avatarViewModel.AvatarMessage += OnAvatarMessage;
            avatarViewModel.AvatarSettingsChanged += ShowAvatar;
            avatarViewModel.CommandPicked += () =>
            {
                InputTextBox.Focus();
                InputTextBox.CaretIndex = InputTextBox.Text?.Length ?? 0;
            };
            ShowAvatar();
        }

        if (DataContext is MainViewModel hookViewModel) _ = RunTestHooksAsync(hookViewModel);
        // Wired up here, not via a plain KeyDown="..." XAML attribute on
        // the TextBox, and explicitly at the Tunnel routing strategy - see
        // OnInputTextBoxKeyDown's own comment for why a Bubble-phase
        // handler arrives too late to intercept TextBox's own AcceptsReturn
        // newline insertion: a Bubble-attached handler never runs for Enter
        // at all, since AcceptsReturn's own internal handling already
        // consumed (and marked Handled on) the event before an ordinary
        // instance handler on the same element sees it.
        InputTextBox.AddHandler(InputElement.KeyDownEvent, OnInputTextBoxKeyDown, RoutingStrategies.Tunnel);

        if (DataContext is MainViewModel viewModel)
        {
            await viewModel.InitializeAsync(CancellationToken.None);
        }
    }

    private void OnSessionTitleKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: ChatSessionSummary session } textBox) return;

        if (e.Key == Key.Enter)
        {
            session.IsEditingTitle = false;
            if (DataContext is MainViewModel viewModel) viewModel.CommitRename(session);
        }
        else if (e.Key == Key.Escape)
        {
            session.IsEditingTitle = false;
        }
    }

    // Avalonia's TextBox has no built-in "Enter submits" behaviour the way
    // some frameworks' single-line input controls do - AcceptsReturn="False"
    // only stops it inserting a newline, it doesn't wire Enter to anything.
    // Enter sends, Shift+Enter inserts a newline (deliberately not handled
    // here, letting AcceptsReturn's own default behaviour through).
    //
    // Must be wired at the Tunnel routing strategy (see OnWindowOpened),
    // not via a plain Bubble-phase KeyDown="..." attribute: once
    // AcceptsReturn="True" is set for the multi-line input box, Enter stops
    // sending messages entirely, because TextBox's own internal
    // AcceptsReturn handling (inserting the newline) runs during the same
    // Bubble phase and marks the event Handled before an ordinary instance
    // handler on the same element ever sees it. Attaching at Tunnel instead
    // means this runs FIRST, on the way down - if it sends and marks the
    // event Handled, TextBox's own newline-insertion (which only runs
    // later, during Bubble) never fires at all.
    private void OnInputTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers != KeyModifiers.Shift && DataContext is MainViewModel viewModel)
        {
            if (viewModel.InputIsCommand)
            {
                _ = viewModel.RunCommandAsync(); // answered by the app now, even while a reply runs or with no model
                e.Handled = true;
            }
            else if (viewModel.SendCommand.CanExecute(null))
            {
                viewModel.SendCommand.Execute(null);
                e.Handled = true;
            }
            else if (viewModel.IsBusy)
            {
                viewModel.QueueTypedMessage(); // a reply is being worked on: queue the message
                e.Handled = true;
            }
        }
    }

    // Opens Avalonia's own StorageProvider file picker (the
    // Avalonia-idiomatic replacement for WPF's Microsoft.Win32.
    // OpenFileDialog, which doesn't exist here) and hands the picked path
    // straight to MainViewModel.AttachFile, which does the actual text
    // extraction. File pickers are inherently a View-side concern in
    // Avalonia - there's no ViewModel-friendly equivalent - so this stays
    // a plain code-behind handler rather than a [RelayCommand].
    private async void OnAttachFileClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || DataContext is not MainViewModel viewModel) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Attach a file to analyze in this chat",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Supported files") { Patterns = ["*.pdf", "*.docx", "*.xlsx", "*.txt", "*.md", "*.csv", "*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp", "*.webp"] },
                FilePickerFileTypes.All,
            ],
        });

        if (files.Count > 0 && files[0].TryGetLocalPath() is { } localPath)
        {
            viewModel.AttachFile(localPath);
        }
    }

    // Same "picker is View-side" reasoning as OnAttachFileClick:
    // opens Avalonia's own StorageProvider save-file dialog, then hands the
    // picked destination straight to MainViewModel.ExportSessionToMarkdown,
    // which does the actual read/build/write work. Triggered from the row's
    // right-click context menu (a MenuItem, not a Button - see the sidebar
    // row's own comment in MainWindow.axaml) - its
    // DataContext is still the row's own ChatSessionSummary, since Avalonia
    // resolves $parent/DataContext bindings inside a ContextMenu back
    // through its placement target's own visual tree.
    private async void OnExportToMarkdownClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || sender is not MenuItem { DataContext: ChatSessionSummary session } || DataContext is not MainViewModel viewModel) return;

        var sanitizedTitle = string.Concat(session.Title.Split(Path.GetInvalidFileNameChars()));

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export chat to Markdown",
            SuggestedFileName = $"{sanitizedTitle}.md",
            DefaultExtension = "md",
            FileTypeChoices = [new FilePickerFileType("Markdown files") { Patterns = ["*.md"] }, FilePickerFileTypes.All],
        });

        if (file?.TryGetLocalPath() is { } localPath)
        {
            viewModel.ExportSessionToMarkdown(session, localPath);
        }
    }

    // Commits a sidebar row's rename once the user clicks/tabs away - the
    // TextBox's own two-way Text binding has already pushed the edited
    // value into the ChatSessionSummary by the time this fires, so this
    // just needs to persist whatever's currently there.
    private void OnSessionTitleLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: ChatSessionSummary session } && DataContext is MainViewModel viewModel)
        {
            session.IsEditingTitle = false;
            viewModel.CommitRename(session);
        }
    }

    // Save/copy-image follow-up - same "picker is View-side" reasoning as
    // OnAttachFileClick/OnExportToMarkdownClick. Copies the real on-disk
    // generated-image file straight to the picked destination - no
    // re-encoding needed, it's already a real PNG.
    private async void OnSaveImageClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || sender is not Button { DataContext: ChatMessageViewModel { GeneratedImagePath: { } imagePath } }) return;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save image",
            SuggestedFileName = Path.GetFileName(imagePath),
            DefaultExtension = "png",
            FileTypeChoices = [new FilePickerFileType("PNG image") { Patterns = ["*.png"] }, FilePickerFileTypes.All],
        });

        if (file?.TryGetLocalPath() is { } localPath)
        {
            File.Copy(imagePath, localPath, overwrite: true);
        }
    }

    // The Continue button under a reply that stopped at the output limit.
    private void OnContinueReplyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel) viewModel.ContinueReplyCommand.Execute(null);
    }

    // Avalonia 12's clipboard API (IClipboard.SetDataAsync(IAsyncDataTransfer))
    // has real, first-class cross-platform image support via DataFormat.Bitmap
    // - confirmed via reflection against the installed Avalonia.Base.dll
    // before writing this, not assumed. DataTransfer itself implements
    // IAsyncDataTransfer directly, so no separate sync-to-async wrapper is
    // needed.
    private async void OnCopyImageClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.Clipboard is null || sender is not Button { DataContext: ChatMessageViewModel { GeneratedImagePath: { } imagePath } }) return;

        var bitmap = new Avalonia.Media.Imaging.Bitmap(imagePath);
        var dataTransfer = new DataTransfer();
        dataTransfer.Add(DataTransferItem.Create(DataFormat.Bitmap, bitmap));
        await topLevel.Clipboard.SetDataAsync(dataTransfer);
    }

    // Copy-regression fix - right-click a bubble to copy its raw Text,
    // regardless of whether the plain streaming TextBox or the Markdown-
    // rendered content is currently showing (see the ContextMenu's own
    // comment in the XAML for why this was needed at all). SetTextAsync is
    // a ClipboardExtensions convenience method (Avalonia.Input.Platform) -
    // confirmed via reflection this exists alongside the lower-level
    // SetDataAsync used for images above.
    private async void OnCopyMessageTextClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.Clipboard is null || sender is not MenuItem { DataContext: ChatMessageViewModel bubble }) return;

        await topLevel.Clipboard.SetTextAsync(bubble.Text);
    }
}
