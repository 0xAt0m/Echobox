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

/// <summary>Choix de ce qu'on reprend d'une sauvegarde (sons, réglages, ajout ou remplacement).</summary>
public sealed class ImportBackupWindow : Window
{
    private readonly CheckBox _sounds;
    private readonly RadioButton _add;
    private readonly RadioButton _replace;
    private readonly CheckBox _settings;
    private readonly Button _ok;

    public ImportOptions Options => new()
    {
        Sounds = _sounds.IsChecked == true,
        ReplaceSounds = _replace.IsChecked == true,
        Settings = _settings.IsChecked == true
    };

    public ImportBackupWindow(BackupManifest manifest, int currentSoundCount)
    {
        Title = "Importer une sauvegarde";
        Width = 500; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Icon = AppIcon.Image;
        Background = (Brush)Application.Current.Resources["Bg"];
        Foreground = (Brush)Application.Current.Resources["Fg"];
        var muted = (Brush)Application.Current.Resources["Muted"];

        var panel = new StackPanel { Margin = new Thickness(20) };
        var origin = manifest.CreatedAt == default ? "" : $" du {manifest.CreatedAt:dd/MM/yyyy à HH:mm}";
        var version = manifest.AppVersion == null ? "" : $" (Echobox {manifest.AppVersion})";
        panel.Children.Add(new TextBlock
        {
            Text = $"Sauvegarde{origin}{version} : {manifest.SoundCount} son(s).",
            FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });

        _sounds = new CheckBox
        {
            Content = $"Sons ({manifest.SoundCount}) avec leurs icônes, raccourcis, volumes et rognages",
            IsChecked = manifest.SoundCount > 0, IsEnabled = manifest.SoundCount > 0, Margin = new Thickness(0, 16, 0, 6)
        };
        panel.Children.Add(_sounds);
        _add = new RadioButton
        {
            Content = $"Les ajouter à mes {currentSoundCount} son(s) actuel(s)", GroupName = "mode",
            IsChecked = true, Margin = new Thickness(24, 2, 0, 2)
        };
        _replace = new RadioButton
        {
            Content = "Remplacer mes sons actuels", GroupName = "mode", Margin = new Thickness(24, 2, 0, 2)
        };
        if (currentSoundCount > 0)
        {
            panel.Children.Add(_add);
            panel.Children.Add(_replace);
        }

        _settings = new CheckBox
        {
            Content = new TextBlock
            {
                Text = "Réglages : volumes, voix et mixage, apparence, démarrage, raccourci « Tout arrêter », périphériques audio",
                TextWrapping = TextWrapping.Wrap
            },
            IsChecked = true, Margin = new Thickness(0, 12, 0, 0)
        };
        panel.Children.Add(_settings);

        panel.Children.Add(new TextBlock
        {
            Text = "Les périphériques audio sont retrouvés par leur nom (micro, casque, VB-Cable) ; ceux absents de ce PC restent inchangés. " +
                   "Une copie de tes sons et réglages actuels est enregistrée avant l'import. Echobox redémarre ensuite.",
            Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0)
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = "Annuler", IsCancel = true, Margin = new Thickness(0, 0, 8, 0),
                                  Style = (Style)Application.Current.Resources["FlatButton"],
                                  Background = (Brush)Application.Current.Resources["PanelHover"] };
        _ok = new Button { Content = "Importer", IsDefault = true, Style = (Style)Application.Current.Resources["FlatButton"] };
        _ok.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(_ok);
        panel.Children.Add(buttons);
        Content = panel;

        void Sync(object? s, RoutedEventArgs? e)
        {
            _add.IsEnabled = _replace.IsEnabled = _sounds.IsChecked == true;
            _ok.IsEnabled = _sounds.IsChecked == true || _settings.IsChecked == true;
        }
        _sounds.Click += Sync;
        _settings.Click += Sync;
        Sync(null, null);
    }
}
