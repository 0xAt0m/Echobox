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

/// <summary>Liste de sons à cocher, avec « Tous » / « Aucun » et le nombre choisi.</summary>
public sealed class SoundPicker : StackPanel
{
    private readonly List<(SoundItem item, CheckBox box)> _rows = new();
    private readonly TextBlock _count;
    public event Action? Changed;

    public IReadOnlyCollection<string> SelectedIds => _rows.Where(r => r.box.IsChecked == true).Select(r => r.item.Id).ToList();
    public int SelectedCount => _rows.Count(r => r.box.IsChecked == true);
    public int Total => _rows.Count;

    public SoundPicker(IEnumerable<SoundItem> sounds, Func<SoundItem, bool> isChecked)
    {
        var muted = (Brush)Application.Current.Resources["Muted"];
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var all = SmallButton("Tous");
        var none = SmallButton("Aucun");
        all.Click += (_, _) => SetAll(true);
        none.Click += (_, _) => SetAll(false);
        DockPanel.SetDock(none, Dock.Right);
        DockPanel.SetDock(all, Dock.Right);
        bar.Children.Add(none);
        bar.Children.Add(all);
        _count = new TextBlock { Foreground = muted, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(_count);
        Children.Add(bar);

        var list = new StackPanel { Margin = new Thickness(4) };
        foreach (var s in sounds.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var label = s.Hotkey == null ? s.Name : $"{s.Name}   ({s.Hotkey})";
            var box = new CheckBox { Content = label, IsChecked = isChecked(s), Margin = new Thickness(0, 2, 0, 2) };
            box.Click += (_, _) => Update();
            list.Children.Add(box);
            _rows.Add((s, box));
        }
        Children.Add(new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["PanelHover"],
            CornerRadius = new CornerRadius(4),
            Child = new ScrollViewer { Content = list, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        });
        Update();
    }

    public void SetAll(bool value)
    {
        foreach (var (_, box) in _rows) box.IsChecked = value;
        Update();
    }

    private void Update()
    {
        _count.Text = $"{SelectedCount} son(s) sur {Total}";
        Changed?.Invoke();
    }

    private static Button SmallButton(string text) => new()
    {
        Content = text, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2),
        Style = (Style)Application.Current.Resources["FlatButton"],
        Background = (Brush)Application.Current.Resources["PanelHover"]
    };
}

/// <summary>Éléments communs aux fenêtres d'export et d'import.</summary>
public abstract class BackupWindowBase : Window
{
    protected readonly StackPanel Panel = new() { Margin = new Thickness(20) };
    protected readonly Brush Muted = (Brush)Application.Current.Resources["Muted"];
    protected Button OkButton = null!;

    protected BackupWindowBase(string title)
    {
        Title = title;
        Width = 540; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Icon = AppIcon.Image;
        Background = (Brush)Application.Current.Resources["Bg"];
        Foreground = (Brush)Application.Current.Resources["Fg"];
        Content = new ScrollViewer { Content = Panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 760 };
    }

    protected TextBlock Heading(string text, double top = 16) => Add(new TextBlock
    {
        Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 6)
    });

    protected TextBlock Note(string text, double top = 4) => Add(new TextBlock
    {
        Text = text, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0)
    });

    protected CheckBox Option(string text, string? detail, bool isChecked, double left = 0)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        if (detail != null) content.Children.Add(new TextBlock { Text = detail, Foreground = Muted, TextWrapping = TextWrapping.Wrap });
        var box = new CheckBox { Content = content, IsChecked = isChecked, Margin = new Thickness(left, 4, 0, 4) };
        box.Click += (_, _) => Sync();
        return Add(box);
    }

    protected T Add<T>(T element) where T : UIElement
    {
        Panel.Children.Add(element);
        return element;
    }

    protected void Buttons(string okText)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = "Annuler", IsCancel = true, Margin = new Thickness(0, 0, 8, 0),
                                  Style = (Style)Application.Current.Resources["FlatButton"],
                                  Background = (Brush)Application.Current.Resources["PanelHover"] };
        OkButton = new Button { Content = okText, IsDefault = true, Style = (Style)Application.Current.Resources["FlatButton"] };
        OkButton.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(OkButton);
        Add(buttons);
    }

    /// <summary>Met à jour l'état des contrôles (activés, bouton OK) après un changement.</summary>
    protected abstract void Sync();

    protected static BackupParts Flag(CheckBox? box, BackupParts part) => box?.IsChecked == true ? part : BackupParts.None;
}

/// <summary>
/// Choix de ce qu'on exporte : tout (changer de PC), quelques sons (les partager avec des amis),
/// ou n'importe quel mélange des deux.
/// </summary>
public sealed class ExportBackupWindow : BackupWindowBase
{
    private readonly CheckBox _sounds;
    private readonly SoundPicker _picker;
    private readonly CheckBox _soundHotkeys;
    private readonly CheckBox _audio;
    private readonly CheckBox _shortcuts;
    private readonly CheckBox _appearance;
    private readonly TextBlock _summary;

    public ExportOptions Options => new()
    {
        Parts = Flag(_sounds, BackupParts.Sounds) | Flag(_soundHotkeys, BackupParts.SoundHotkeys) |
                Flag(_audio, BackupParts.Audio) | Flag(_shortcuts, BackupParts.Shortcuts) | Flag(_appearance, BackupParts.Appearance),
        SoundIds = _picker.SelectedCount == _picker.Total ? null : _picker.SelectedIds
    };

    /// <param name="preselected">Sons à cocher (partage d'un son depuis son menu) ; null = sauvegarde complète.</param>
    public ExportBackupWindow(AppConfig config, IReadOnlyCollection<string>? preselected) : base("Exporter")
    {
        Note("Que veux-tu exporter ?", 0).Foreground = (Brush)Application.Current.Resources["Fg"];
        var presets = Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) });
        var full = PresetButton("Tout, pour changer de PC");
        var share = PresetButton("Des sons, pour les partager");
        presets.Children.Add(full);
        presets.Children.Add(share);

        Heading("Sons");
        _sounds = Option("Sons", "Fichiers audio, icônes, volumes et rognages.", config.Sounds.Count > 0);
        _picker = Add(new SoundPicker(config.Sounds, s => preselected == null || preselected.Contains(s.Id)) { Margin = new Thickness(24, 0, 0, 4) });
        _picker.Changed += Sync;
        _soundHotkeys = Option("Avec leurs raccourcis clavier", "À décocher pour un partage : tes amis ont leurs propres raccourcis.",
                               preselected == null, left: 24);

        Heading("Réglages");
        var pre = preselected == null;
        _audio = Option("Audio et voix", "Micro, casque et VB-Cable (retrouvés par leur nom), volumes, réduction de bruit, porte, baisse des sons, limiteur, intensité des effets de voix, normalisation.", pre);
        _shortcuts = Option("Raccourcis « Tout arrêter » et effets de voix", null, pre);
        _appearance = Option("Apparence et démarrage", "Thème, couleur, disposition, lancement avec Windows, mises à jour.", pre);

        _summary = Note("", 14);
        Buttons("Exporter…");

        full.Click += (_, _) =>
        {
            _sounds.IsChecked = _soundHotkeys.IsChecked = _audio.IsChecked = _shortcuts.IsChecked = _appearance.IsChecked = true;
            _picker.SetAll(true);
        };
        share.Click += (_, _) =>
        {
            _sounds.IsChecked = true;
            _soundHotkeys.IsChecked = _audio.IsChecked = _shortcuts.IsChecked = _appearance.IsChecked = false;
            Sync();
        };
        Sync();
    }

    private Button PresetButton(string text) => new()
    {
        Content = text, Margin = new Thickness(0, 0, 8, 0),
        Style = (Style)Application.Current.Resources["FlatButton"],
        Background = (Brush)Application.Current.Resources["PanelHover"]
    };

    protected override void Sync()
    {
        if (_summary == null) return; // pendant la construction
        var sounds = _sounds.IsChecked == true;
        _picker.IsEnabled = _soundHotkeys.IsEnabled = sounds;
        _picker.Opacity = sounds ? 1 : 0.45;
        var n = sounds ? _picker.SelectedCount : 0;
        var settings = new List<string>();
        if (_audio.IsChecked == true) settings.Add("audio et voix");
        if (_shortcuts.IsChecked == true) settings.Add("raccourcis");
        if (_appearance.IsChecked == true) settings.Add("apparence");
        _summary.Text = (n, settings.Count) switch
        {
            (0, 0) => "Rien n'est sélectionné.",
            (_, 0) => $"{n} son(s), sans aucun réglage : idéal pour un partage.",
            (0, _) => "Réglages : " + string.Join(", ", settings) + ". Aucun son.",
            _ => $"{n} son(s) et réglages : " + string.Join(", ", settings) + "."
        };
        OkButton.IsEnabled = n > 0 || settings.Count > 0;
    }
}

/// <summary>Choix de ce qu'on reprend d'une archive (sons choisis, réglages, ajout ou remplacement).</summary>
public sealed class ImportBackupWindow : BackupWindowBase
{
    private readonly CheckBox? _sounds;
    private readonly SoundPicker? _picker;
    private readonly RadioButton? _replace;
    private readonly CheckBox? _soundHotkeys;
    private readonly CheckBox? _audio;
    private readonly CheckBox? _shortcuts;
    private readonly CheckBox? _appearance;
    private readonly TextBlock _restartNote;

    public ImportOptions Options => new()
    {
        Parts = Flag(_sounds, BackupParts.Sounds) | Flag(_soundHotkeys, BackupParts.SoundHotkeys) |
                Flag(_audio, BackupParts.Audio) | Flag(_shortcuts, BackupParts.Shortcuts) | Flag(_appearance, BackupParts.Appearance),
        SoundIds = _picker == null || _picker.SelectedCount == _picker.Total ? null : _picker.SelectedIds,
        ReplaceSounds = _replace?.IsChecked == true
    };

    public ImportBackupWindow(BackupContents backup, int currentSoundCount) : base("Importer")
    {
        var m = backup.Manifest;
        var origin = m.CreatedAt == default ? "" : $" du {m.CreatedAt:dd/MM/yyyy à HH:mm}";
        var version = m.AppVersion == null ? "" : $" (Echobox {m.AppVersion})";
        var kind = (m.Contents & BackupParts.Settings) == 0 ? "Pack de sons" : "Sauvegarde";
        Heading($"{kind}{origin}{version}", 0);

        if (m.Has(BackupParts.Sounds) && backup.Config.Sounds.Count > 0)
        {
            Heading("Sons");
            _sounds = Option("Sons", null, true);
            _picker = Add(new SoundPicker(backup.Config.Sounds, _ => true) { Margin = new Thickness(24, 0, 0, 4) });
            _picker.Changed += Sync;
            if (m.Has(BackupParts.SoundHotkeys) && backup.Config.Sounds.Any(s => s.Hotkey != null))
                _soundHotkeys = Option("Avec leurs raccourcis clavier", "Un raccourci déjà utilisé ici n'est pas repris.", true, left: 24);
            if (currentSoundCount > 0)
            {
                Add(new RadioButton { Content = $"Les ajouter à mes {currentSoundCount} son(s)", GroupName = "mode", IsChecked = true, Margin = new Thickness(24, 6, 0, 2) });
                _replace = Add(new RadioButton { Content = "Remplacer mes sons actuels", GroupName = "mode", Margin = new Thickness(24, 2, 0, 2) });
            }
        }

        if ((m.Contents & BackupParts.Settings) != 0)
        {
            Heading("Réglages");
            if (m.Has(BackupParts.Audio))
                _audio = Option("Audio et voix", "Périphériques retrouvés par leur nom ; ceux absents de ce PC restent inchangés.", true);
            if (m.Has(BackupParts.Shortcuts))
                _shortcuts = Option("Raccourcis « Tout arrêter » et effets de voix", null, true);
            if (m.Has(BackupParts.Appearance))
                _appearance = Option("Apparence et démarrage", null, true);
        }

        Note("Une copie de tes sons et réglages actuels est enregistrée avant l'import.", 14);
        _restartNote = Note("Echobox redémarre ensuite pour appliquer les réglages.");
        Buttons("Importer");
        Sync();
    }

    protected override void Sync()
    {
        if (_restartNote == null) return; // pendant la construction
        var sounds = _sounds?.IsChecked == true;
        if (_picker != null) { _picker.IsEnabled = sounds; _picker.Opacity = sounds ? 1 : 0.45; }
        if (_soundHotkeys != null) _soundHotkeys.IsEnabled = sounds;
        var settings = _audio?.IsChecked == true || _shortcuts?.IsChecked == true || _appearance?.IsChecked == true;
        _restartNote.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        OkButton.IsEnabled = (sounds && _picker?.SelectedCount > 0) || settings;
    }
}
