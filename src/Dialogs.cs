using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Echobox;

/// <summary>Petite fenêtre qui capture une combinaison de touches.</summary>
public sealed class HotkeyCaptureWindow : Window
{
    public HotkeyDef? Result { get; private set; }
    public bool Cleared { get; private set; }
    private readonly TextBlock _preview;

    public HotkeyCaptureWindow(string soundName)
    {
        Title = "Raccourci clavier";
        Width = 420; Height = 220;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Icon = AppIcon.Image;
        Background = (Brush)Application.Current.Resources["Bg"];
        Foreground = (Brush)Application.Current.Resources["Fg"];

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Appuie sur la combinaison pour « {soundName} ».",
            FontSize = 14, TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Conseil : utilise un modificateur (Ctrl, Alt, Maj) ou une touche peu utilisée (pavé numérique, F13–F24).\nÉchap : annuler · Retour arrière : supprimer le raccourci.",
            Foreground = (Brush)Application.Current.Resources["Muted"],
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12)
        });
        _preview = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Text = "…" };
        panel.Children.Add(_preview);
        Content = panel;

        PreviewKeyDown += OnKey;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if (key == Key.Escape && mods == ModifierKeys.None) { DialogResult = false; return; }
        if (key == Key.Back && mods == ModifierKeys.None) { Cleared = true; DialogResult = true; return; }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            _preview.FontSize = 22;
            _preview.Text = new HotkeyDef { Modifiers = mods, Key = Key.None }.ToString().Replace("None", "…");
            return;
        }

        // AltGr = Ctrl gauche + Alt droit pour Windows : c'est la touche des caractères (#, @, €…),
        // les raccourcis l'ignorent. On demande la vraie touche Alt (à gauche).
        if (Keyboard.IsKeyDown(Key.RightAlt) && !Keyboard.IsKeyDown(Key.LeftAlt) && !Keyboard.IsKeyDown(Key.RightCtrl)
            && mods.HasFlag(ModifierKeys.Control))
        {
            _preview.Text = "AltGr sert à écrire des caractères : utilise Ctrl + la touche Alt de gauche.";
            _preview.FontSize = 14;
            _preview.TextWrapping = TextWrapping.Wrap;
            return;
        }

        Result = new HotkeyDef { Modifiers = mods, Key = key };
        DialogResult = true;
    }
}

/// <summary>Fenêtre de saisie d'un texte (renommer un son).</summary>
public sealed class TextPromptWindow : Window
{
    private readonly TextBox _box;
    public string Value => _box.Text.Trim();

    public TextPromptWindow(string title, string initial)
    {
        Title = title;
        Width = 380; Height = 150;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Icon = AppIcon.Image;
        Background = (Brush)Application.Current.Resources["Bg"];
        Foreground = (Brush)Application.Current.Resources["Fg"];

        var panel = new StackPanel { Margin = new Thickness(16) };
        _box = new TextBox { Text = initial, FontSize = 14, Padding = new Thickness(4) };
        var ok = new Button { Content = "OK", IsDefault = true, Margin = new Thickness(0, 12, 0, 0),
                              HorizontalAlignment = HorizontalAlignment.Right,
                              Style = (Style)Application.Current.Resources["FlatButton"] };
        ok.Click += (_, _) => DialogResult = !string.IsNullOrWhiteSpace(_box.Text);
        panel.Children.Add(_box);
        panel.Children.Add(ok);
        Content = panel;
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }
}
