using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using CitraiaAvalonia.Prompts;

namespace CitraiaAvalonia.Views;

/// <summary>
/// Asks for the variables of a saved prompt: one box for each placeholder. ShowAsync returns every value typed, or
/// null when cancelled (closing the window any other way counts as Cancel).
/// </summary>
public partial class PromptValuesDialog : Window
{
    private readonly List<(PromptVariable Variable, TextBox Box)> _fields = [];
    private readonly string _promptText = "";

    public PromptValuesDialog()
    {
        InitializeComponent();
    }

    private PromptValuesDialog(SavedPrompt prompt, List<PromptVariable> needed, IReadOnlyDictionary<string, string> values, string okText) : this()
    {
        _promptText = prompt.Body;
        TitleText.Text = "/" + prompt.Name;
        DescriptionText.Text = prompt.Description;
        DescriptionText.IsVisible = prompt.Description.Length > 0;
        OkButton.Content = okText;

        foreach (var variable in needed)
        {
            var box = new TextBox
            {
                Text = values.GetValueOrDefault(variable.Name, ""),
                PlaceholderText = variable.Default,
                AcceptsReturn = true,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                MinHeight = 60,
                MaxHeight = 200,
            };
            var hint = new TextBlock
            {
                Text = variable.Required ? "Needed" : $"Optional (otherwise: {variable.Default})",
                FontSize = 12,
            };
            hint.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("TextMuted"));
            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(new TextBlock { Text = variable.Name });
            panel.Children.Add(box);
            panel.Children.Add(hint);
            Fields.Children.Add(panel);
            _fields.Add((variable, box));
        }
        Opened += (_, _) => _fields.FirstOrDefault().Box?.Focus();
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        var typed = _fields.ToDictionary(f => f.Variable.Name, f => f.Box.Text ?? "");
        var absent = PromptTemplate.Missing(_promptText, typed);
        if (absent.Count > 0)
        {
            ErrorText.Text = "Fill in: " + string.Join(", ", absent.Select(v => v.Name));
            ErrorText.IsVisible = true;
            return;
        }
        Close(typed);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    public static async Task<Dictionary<string, string>?> ShowAsync(SavedPrompt prompt, List<PromptVariable> needed, IReadOnlyDictionary<string, string> values, string okText)
    {
        var dialog = new PromptValuesDialog(prompt, needed, values, okText);

        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return await dialog.ShowDialog<Dictionary<string, string>?>(owner);
        }

        dialog.Show();
        return null;
    }
}
