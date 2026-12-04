using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace CitraiaAvalonia.Controls;

/// <summary>
/// A box for an API key: shown as dots, with an eye button inside it to show or hide what was typed.
/// It is an ordinary TextBox in every other way (bind Text as usual), and looks like one because it uses the TextBox style.
/// Usage: &lt;ctl:SecretTextBox Text="{Binding ApiKey}" /&gt;.
/// </summary>
public class SecretTextBox : TextBox
{
    // Without this the control would look for a style named after itself and find none, so it would draw unstyled.
    protected override Type StyleKeyOverride => typeof(TextBox);

    public SecretTextBox()
    {
        PasswordChar = '•';
        var icon = new Icon { Kind = "eye", Width = 16, Height = 16 };
        var toggle = new Button
        {
            Content = icon,
            Padding = new Avalonia.Thickness(5),
            Margin = new Avalonia.Thickness(0, 0, 3, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Avalonia.Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false, // pressing it must not take the focus (and the caret) out of the box
        };
        ToolTip.SetTip(toggle, "Show the key");
        toggle.Click += (_, _) =>
        {
            RevealPassword = !RevealPassword;
            icon.Kind = RevealPassword ? "eye-off" : "eye";
            ToolTip.SetTip(toggle, RevealPassword ? "Hide the key" : "Show the key");
        };
        InnerRightContent = toggle;
    }
}
