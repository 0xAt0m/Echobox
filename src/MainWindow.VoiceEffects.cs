using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Echobox.Audio;

namespace Echobox;

/// <summary>Page « Effets de voix » : choix de l'effet, intensité, raccourcis et retour dans le casque.</summary>
public partial class MainWindow
{
    /// <summary>Effet dont on règle l'intensité (le dernier cliqué, même s'il a été coupé depuis).</summary>
    private VoiceEffectKind _editingEffect = VoiceEffectKind.Robot;
    private bool _voiceUiLoading;

    private void InitVoiceEffects()
    {
        _voiceUiLoading = true;
        _config.VoiceEffectHotkeys ??= new();
        _config.VoiceEffectAmounts ??= new();
        foreach (var info in VoiceEffectInfo.All)
            _engine.Settings.SetEffectAmount(info.Kind, AmountOf(info));
        // Toujours la voix normale au démarrage : pas de surprise dans Discord.
        _engine.Settings.VoiceEffect = VoiceEffectKind.None;

        VoiceMonitorCombo.Items.Clear();
        foreach (var (mode, label) in new[]
        {
            (VoiceMonitorMode.Never, "Jamais"),
            (VoiceMonitorMode.WithEffect, "Seulement quand un effet est actif (conseillé)"),
            (VoiceMonitorMode.Always, "Toujours"),
        })
        {
            var item = new ComboBoxItem { Content = label, Tag = mode };
            VoiceMonitorCombo.Items.Add(item);
            if ((int)mode == _config.VoiceMonitorMode) VoiceMonitorCombo.SelectedItem = item;
        }
        if (VoiceMonitorCombo.SelectedItem == null) VoiceMonitorCombo.SelectedIndex = (int)VoiceMonitorMode.WithEffect;
        _engine.Settings.VoiceMonitorMode = Enum.IsDefined(typeof(VoiceMonitorMode), _config.VoiceMonitorMode)
            ? (VoiceMonitorMode)_config.VoiceMonitorMode
            : VoiceMonitorMode.WithEffect;
        VoiceMonitorVolSlider.Value = _config.VoiceMonitorVolume;
        _engine.SetVoiceMonitorVolume(_config.VoiceMonitorVolume);
        EffectCueCheck.IsChecked = _config.VoiceEffectCue;

        ScaleKeyCombo.Items.Clear();
        for (int k = 0; k < 12; k++)
        {
            var item = new ComboBoxItem { Content = Music.NoteNames[k], Tag = k };
            ScaleKeyCombo.Items.Add(item);
            if (k == ((_config.ScaleKey % 12) + 12) % 12) ScaleKeyCombo.SelectedItem = item;
        }
        ScaleCombo.Items.Clear();
        foreach (var (scale, label) in new[]
        {
            (MusicalScale.Major, "Majeure"),
            (MusicalScale.Minor, "Mineure"),
            (MusicalScale.Pentatonic, "Pentatonique (très juste)"),
            (MusicalScale.Chromatic, "Chromatique (toutes les notes)"),
        })
        {
            var item = new ComboBoxItem { Content = label, Tag = scale };
            ScaleCombo.Items.Add(item);
            if ((int)scale == _config.Scale) ScaleCombo.SelectedItem = item;
        }
        if (ScaleCombo.SelectedItem == null) ScaleCombo.SelectedIndex = 0;
        _engine.Settings.ScaleKey = _config.ScaleKey;
        _engine.Settings.Scale = Enum.IsDefined(typeof(MusicalScale), _config.Scale) ? (MusicalScale)_config.Scale : MusicalScale.Major;
        _voiceUiLoading = false;

        BuildEffectTiles();
        UpdateVoiceEffectUi();
    }

    private float AmountOf(VoiceEffectInfo info) =>
        _config.VoiceEffectAmounts.TryGetValue(info.Id, out var a) ? Math.Clamp(a, 0f, 1f) : info.DefaultAmount;

    // ---------- Activer / couper ----------

    /// <summary>Clic ou raccourci : active l'effet, ou revient à la voix normale s'il était déjà actif.</summary>
    private void ToggleEffect(VoiceEffectKind kind, bool fromHotkey)
    {
        var current = _engine.Settings.VoiceEffect;
        var next = kind == current ? VoiceEffectKind.None : kind;
        SetEffect(next);
        if (fromHotkey && _config.VoiceEffectCue && next != current) _engine.PlayCue(on: next != VoiceEffectKind.None);
    }

    private void SetEffect(VoiceEffectKind kind)
    {
        _engine.Settings.VoiceEffect = kind;
        if (kind != VoiceEffectKind.None) _editingEffect = kind;
        BuildEffectTiles();
        UpdateVoiceEffectUi();
    }

    private void VoiceEffectBadge_Click(object sender, MouseButtonEventArgs e) => SetEffect(VoiceEffectKind.None);

    // ---------- Tuiles ----------

    private void BuildEffectTiles()
    {
        if (EffectTiles == null) return;
        EffectTiles.Children.Clear();
        var active = _engine.Settings.VoiceEffect;
        foreach (var info in VoiceEffectInfo.All)
        {
            var isActive = info.Kind == active;
            var hotkey = _config.VoiceEffectHotkeys.TryGetValue(info.Id, out var h) ? h : null;
            var conflict = _hotkeyConflicts.Contains("fx:" + info.Id);

            var glyph = new TextBlock
            {
                Style = (Style)FindResource("Icon"),
                Text = info.Glyph,
                FontSize = 22,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            var name = new TextBlock
            {
                Text = info.Name,
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                Margin = new Thickness(0, 10, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var keyText = new TextBlock
            {
                Text = hotkey?.ToString() ?? (isActive ? "Actif" : " "),
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0),
                Opacity = isActive ? 0.9 : 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            if (conflict) keyText.Foreground = Red;
            else if (!isActive) keyText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

            var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
            content.Children.Add(glyph);
            content.Children.Add(name);
            content.Children.Add(keyText);

            var button = new Button
            {
                Style = (Style)FindResource("FlatButton"),
                Content = content,
                Width = 150,
                Height = 96,
                Margin = new Thickness(5),
                Padding = new Thickness(14, 10, 14, 10),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                ToolTip = info.Description +
                          (conflict ? "\nCe raccourci est déjà pris par une autre application." : "") +
                          (info.Kind == VoiceEffectKind.None
                              ? "\nClic : revenir à ta voix normale · Clic droit : raccourci"
                              : "\nClic : activer ou couper · Clic droit : raccourci"),
            };
            if (isActive)
            {
                button.SetResourceReference(BackgroundProperty, "Accent");
                button.SetResourceReference(ForegroundProperty, "AccentFg");
            }
            else if (info.Kind == _editingEffect && active == VoiceEffectKind.None)
            {
                button.SetResourceReference(BorderBrushProperty, "Stroke");
            }

            var kind = info.Kind;
            button.Click += (_, _) =>
            {
                if (kind == VoiceEffectKind.None) SetEffect(VoiceEffectKind.None);
                else ToggleEffect(kind, fromHotkey: false);
            };

            var menu = new ContextMenu();
            var set = new MenuItem { Header = "Définir le raccourci…" };
            set.Click += (_, _) => SetEffectHotkey(info);
            menu.Items.Add(set);
            if (hotkey != null)
            {
                var clear = new MenuItem { Header = "Retirer le raccourci" };
                clear.Click += (_, _) =>
                {
                    _config.VoiceEffectHotkeys.Remove(info.Id);
                    ConfigStore.Save(_config);
                    RegisterHotkeys();
                };
                menu.Items.Add(clear);
            }
            button.ContextMenu = menu;

            EffectTiles.Children.Add(button);
        }
    }

    // ---------- Intensité ----------

    private void UpdateVoiceEffectUi()
    {
        if (EffectAmountSlider == null) return;
        var active = _engine.Settings.VoiceEffect;
        var info = VoiceEffectInfo.Of(_editingEffect);

        _voiceUiLoading = true;
        EffectAmountTitle.Text = $"Réglage · {info.Name}" + (active == info.Kind ? "" : " (coupé)");
        EffectAmountSlider.Value = AmountOf(info);
        EffectAmountLabel.Text = "Intensité : " + info.AmountText((float)EffectAmountSlider.Value);
        _voiceUiLoading = false;
        ScalePanel.Visibility = VoiceEffectInfo.UsesScale(info.Kind) ? Visibility.Visible : Visibility.Collapsed;
        EffectAmountHint.Text = active == VoiceEffectKind.None
            ? "Active l'effet pour l'entendre pendant que tu règles son intensité."
            : info.Kind switch
            {
                VoiceEffectKind.Deep or VoiceEffectKind.High or VoiceEffectKind.Monster =>
                    "Change la hauteur de ta voix. Ajoute environ 20 ms de latence, imperceptible dans Discord.",
                VoiceEffectKind.Autotune =>
                    "Parle ou chante : ta voix est recalée en permanence sur les notes de la tonalité. En haut du curseur (défaut), le saut de note est instantané et la note reste plate : l'effet robot le plus fort. Plus bas, plus naturel. Gamme pentatonique ou majeure = effet plus marqué. Ajoute environ 35 ms de latence.",
                VoiceEffectKind.Vocoder =>
                    "Un synthé chante la note de la gamme la plus proche de ta voix, avec tes mots. Articule bien. L'intensité ajoute un chœur (quinte et octave).",
                VoiceEffectKind.Harmony =>
                    "Deux voix ajoutées à la tierce et à la quinte, surtout audibles sur les voyelles tenues. Ajoute environ 35 ms de latence.",
                _ => "Réglé en direct : tes amis entendent le changement tout de suite."
            };

        VoiceMonitorVolLabel.Text = $"Volume · {VoiceMonitorVolSlider.Value:P0}";
        var monitorOff = _engine.Settings.VoiceMonitorMode == VoiceMonitorMode.Never;
        VoiceMonitorVolPanel.IsEnabled = !monitorOff;
        VoiceMonitorVolPanel.Opacity = monitorOff ? 0.45 : 1;

        // Résumé : rappel quand le micro n'est pas branché sur le micro virtuel.
        VoiceSummary.Text = _config.InputDeviceId == null || !_engine.CaptureActive || !_engine.VirtualMicActive
            ? "Ton micro n'est pas actif dans Echobox (Paramètres → Audio) : les effets ne s'appliqueront qu'une fois ton vrai micro et le micro virtuel choisis."
            : "Un effet à la fois, appliqué à ta voix envoyée à Discord. Les sons ne sont pas modifiés. Clic : activer ou couper · Clic droit : raccourci clavier.";

        // Pastille dans la barre latérale.
        if (active == VoiceEffectKind.None)
        {
            VoiceEffectBadge.Visibility = Visibility.Collapsed;
            _tray.SetEffect(null);
        }
        else
        {
            VoiceEffectBadge.Visibility = Visibility.Visible;
            VoiceEffectBadgeText.Text = $"Effet : {VoiceEffectInfo.Of(active).Name}";
            _tray.SetEffect(VoiceEffectInfo.Of(active).Name);
        }
    }

    private void EffectAmount_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _voiceUiLoading) return;
        var info = VoiceEffectInfo.Of(_editingEffect);
        var v = (float)EffectAmountSlider.Value;
        _config.VoiceEffectAmounts[info.Id] = v;
        _engine.Settings.SetEffectAmount(info.Kind, v);
        EffectAmountLabel.Text = "Intensité : " + info.AmountText(v);
        ConfigStore.Save(_config);
    }

    private void Scale_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _voiceUiLoading) return;
        if (ScaleKeyCombo.SelectedItem is ComboBoxItem { Tag: int key })
        {
            _config.ScaleKey = key;
            _engine.Settings.ScaleKey = key;
        }
        if (ScaleCombo.SelectedItem is ComboBoxItem { Tag: MusicalScale scale })
        {
            _config.Scale = (int)scale;
            _engine.Settings.Scale = scale;
        }
        ConfigStore.Save(_config);
    }

    // ---------- Retour dans le casque ----------

    private void VoiceMonitor_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _voiceUiLoading || VoiceMonitorCombo.SelectedItem is not ComboBoxItem { Tag: VoiceMonitorMode mode }) return;
        _config.VoiceMonitorMode = (int)mode;
        _engine.Settings.VoiceMonitorMode = mode;
        ConfigStore.Save(_config);
        UpdateVoiceEffectUi();
    }

    private void VoiceMonitorVol_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || _voiceUiLoading) return;
        _config.VoiceMonitorVolume = (float)VoiceMonitorVolSlider.Value;
        _engine.SetVoiceMonitorVolume(_config.VoiceMonitorVolume);
        VoiceMonitorVolLabel.Text = $"Volume · {VoiceMonitorVolSlider.Value:P0}";
        SyncMixerSliders();
        ConfigStore.Save(_config);
    }

    private void EffectCue_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _config.VoiceEffectCue = EffectCueCheck.IsChecked == true;
        ConfigStore.Save(_config);
    }

    // ---------- Raccourcis ----------

    private void SetEffectHotkey(VoiceEffectInfo info)
    {
        var dlg = new HotkeyCaptureWindow(info.Kind == VoiceEffectKind.None ? "Voix normale" : $"l'effet {info.Name}") { Owner = this };
        _hotkeys.UnregisterAll(); // pour pouvoir saisir une combinaison déjà attribuée
        if (dlg.ShowDialog() == true)
        {
            if (dlg.Cleared) _config.VoiceEffectHotkeys.Remove(info.Id);
            else if (dlg.Result != null)
            {
                // Une combinaison ne peut servir qu'à une seule action.
                foreach (var s in _config.Sounds.Where(s => dlg.Result.SameAs(s.Hotkey))) s.Hotkey = null;
                if (dlg.Result.SameAs(_config.StopAllHotkey)) _config.StopAllHotkey = null;
                RemoveEffectHotkey(dlg.Result);
                _config.VoiceEffectHotkeys[info.Id] = dlg.Result;
            }
            ConfigStore.Save(_config);
        }
        RegisterHotkeys();
        RefreshTiles();
    }

    /// <summary>Retire cette combinaison de tous les effets (elle va servir ailleurs).</summary>
    private void RemoveEffectHotkey(HotkeyDef hotkey)
    {
        foreach (var id in _config.VoiceEffectHotkeys.Where(kv => hotkey.SameAs(kv.Value)).Select(kv => kv.Key).ToList())
            _config.VoiceEffectHotkeys.Remove(id);
    }

    /// <summary>Appelé par RegisterHotkeys, après les sons et « Tout arrêter ».</summary>
    private void RegisterEffectHotkeys()
    {
        foreach (var (id, hotkey) in _config.VoiceEffectHotkeys.ToList())
        {
            if (VoiceEffectInfo.ById(id) is not { } info || hotkey == null) continue;
            var kind = info.Kind;
            Action action = kind == VoiceEffectKind.None
                ? () =>
                {
                    var wasOn = _engine.Settings.VoiceEffect != VoiceEffectKind.None;
                    SetEffect(VoiceEffectKind.None);
                    if (wasOn && _config.VoiceEffectCue) _engine.PlayCue(on: false);
                }
                : () => ToggleEffect(kind, fromHotkey: true);
            if (!_hotkeys.Register(hotkey, action))
                _hotkeyConflicts.Add("fx:" + id);
        }
        BuildEffectTiles();
    }
}
