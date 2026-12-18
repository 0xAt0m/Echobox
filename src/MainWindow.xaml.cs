using System.IO;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using Echobox.Audio;

namespace Echobox;

/// <summary>Ce qu'affiche une tuile de la grille.</summary>
public sealed class SoundTile : INotifyPropertyChanged
{
    public required SoundItem Item { get; init; }
    public string Name => Item.Name;
    public string Initial => string.IsNullOrEmpty(Item.Name) ? "?" : Item.Name[..1].ToUpperInvariant();
    public ImageSource? Icon { get; init; }
    public Brush Color { get; init; } = Brushes.Gray;
    public string HotkeyText { get; init; } = "";
    public string ShortHotkeyText => Item.Hotkey?.ToString() ?? "";
    public Brush HotkeyBrush { get; init; } = Brushes.Gray;
    public int TargetLufs { get; init; } = Loudness.DefaultTarget;
    public string Tooltip => LevelLine + "Clic : jouer · Clic droit : modifier, raccourci, icône, renommer, supprimer";
    public string CompactTooltip => $"{Item.Name}\n{Tooltip}";

    /// <summary>Ligne d'info sous le nom : volume perçu, puis volume réglé si le son a été modifié.</summary>
    public string EditedText
    {
        get
        {
            var parts = new List<string>();
            if (Item.EffectiveLufs is double l) parts.Add($"{l:0} LUFS");
            if (Item.IsEdited) parts.Add($"✂ {Item.Volume:P0}");
            return string.Join(" · ", parts);
        }
    }

    private string LevelLine
    {
        get
        {
            if (Item.EffectiveLufs is not double l) return "";
            var diff = l - TargetLufs;
            var verdict = Math.Abs(diff) < 1 ? "au niveau visé"
                        : diff > 0 ? $"{diff:0.0} dB au-dessus du niveau visé" : $"{-diff:0.0} dB en dessous du niveau visé";
            var peak = Item.MeasuredPeakDb is double p ? $", pic {p + 20 * Math.Log10(Math.Max(Item.Volume, 1e-6)):+0.0;-0.0} dBFS" : "";
            return $"Volume perçu : {l:0.0} LUFS ({verdict}{peak})\n";
        }
    }

    private bool _isPlaying;
    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying == value) return;
            _isPlaying = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPlaying)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayingVisibility)));
        }
    }
    public Visibility PlayingVisibility => _isPlaying ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class MainWindow : Window
{
    private static readonly string[] AudioExtensions = { ".wav", ".mp3", ".m4a", ".aac", ".wma", ".flac", ".aiff", ".aif" };
    private static readonly Color[] Palette =
    {
        Color.FromRgb(0x58, 0x65, 0xF2), Color.FromRgb(0xEB, 0x45, 0x9E), Color.FromRgb(0x3B, 0xA5, 0x5D),
        Color.FromRgb(0xF0, 0x9A, 0x1A), Color.FromRgb(0xED, 0x42, 0x45), Color.FromRgb(0x8B, 0x5C, 0xF6),
        Color.FromRgb(0xF4, 0x7B, 0x67), Color.FromRgb(0x14, 0xB8, 0xA6)
    };
    private static readonly Brush Green = Frozen(Color.FromRgb(0x3B, 0xA5, 0x5D));
    private static readonly Brush Orange = Frozen(Color.FromRgb(0xF0, 0xB2, 0x32));
    private static readonly Brush Red = Frozen(Color.FromRgb(0xED, 0x42, 0x45));

    private readonly AppConfig _config;
    private readonly AudioEngine _engine = new();
    private readonly ConcurrentDictionary<string, CachedSound> _cache = new();
    private readonly HotkeyManager _hotkeys;
    private readonly HashSet<string> _hotkeyConflicts = new();
    private readonly TrayIcon _tray;
    private readonly DeviceWatcher? _deviceWatcher;
    private readonly DispatcherTimer _deviceDebounce;
    private readonly DispatcherTimer _infoTimer;
    private List<SoundTile> _tiles = new();
    private List<string> _warnings = new();
    private bool _loading = true;
    private bool _quitting;

    // Surveillance : réessais espacés si un périphérique reste indisponible.
    private DateTime _nextRetry = DateTime.MinValue;
    private int _retryDelaySeconds = 5;
    private bool _forceRestart;

    private readonly ClipoStream? _clipo;
    private readonly ClipoStream? _clipoVoice;

    public MainWindow(ClipoStream? clipo = null, ClipoStream? clipoVoice = null)
    {
        InitializeComponent();
        _config = ConfigStore.Load();
        _clipo = clipo;
        _clipoVoice = clipoVoice;
        _engine.Clipo = clipo;
        _engine.ClipoVoice = clipoVoice;
        _deviceDebounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _deviceDebounce.Tick += (_, _) => { _deviceDebounce.Stop(); OnDevicesChanged(); };
        _infoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _infoTimer.Tick += (_, _) => { _infoTimer.Stop(); UpdateStatus(); };

        // La fenêtre peut démarrer cachée (zone de notification) : on crée son handle
        // tout de suite pour que les raccourcis globaux marchent sans l'afficher.
        new WindowInteropHelper(this).EnsureHandle();
        _hotkeys = new HotkeyManager(this);
        _tray = new TrayIcon(ShowFromTray, () => _engine.StopAll(), Quit);

        ThemeManager.Apply(_config.Theme, _config.Accent);
        BuildAppearanceChoices();
        ApplyLayout();

        FillDeviceLists();
        MicVolSlider.Value = _config.MicVolume;
        SndVolSlider.Value = _config.SoundsToMicVolume;
        MonVolSlider.Value = _config.MonitorVolume;
        UpdateVolumeLabels();
        InitMixControls();
        InitVoiceEffects();

        AutoStartCheck.IsChecked = _config.AutoStart;
        StartMinimizedCheck.IsChecked = _config.StartMinimized;
        CloseToTrayCheck.IsChecked = _config.CloseToTray;
        AutoUpdateCheck.IsChecked = _config.AutoUpdate;
        UpdateStatusText.Text = Updater.TestBuild == null
            ? $"Version installée : {Updater.CurrentVersion}. Les nouvelles versions sont publiées sur github.com/{Updater.Repository}."
            : $"Version de test installée : {Updater.DisplayVersion}. Les mises à jour sont seulement proposées, jamais installées d'office.";
        AutoStart.Set(_config.AutoStart); // met aussi à jour le chemin si l'appli a été réinstallée ailleurs
        VersionText.Text = $"Version {Updater.DisplayVersion} · sons et réglages dans {ConfigStore.DataDir}";

        _loading = false;
        RestartEngine();
        RegisterHotkeys();
        RefreshTiles();

        try
        {
            _deviceWatcher = new DeviceWatcher(() => Dispatcher.BeginInvoke(() => { _deviceDebounce.Stop(); _deviceDebounce.Start(); }));
        }
        catch { /* sans notifications, la surveillance périodique suffit */ }
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        StartTimers();

        // Vérification des mises à jour à chaque démarrage (quelques secondes après, pour ne pas ralentir le lancement).
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            await CheckForUpdatesAsync(manual: false);
        });

        // Pré-chargement des sons en arrière-plan pour un départ instantané.
        foreach (var s in _config.Sounds.ToList())
            Task.Run(() => TryLoad(s));

        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        // Rouvre sur le même écran, à la même place, fenêtrée ou agrandie, comme à la dernière fermeture.
        _placement = new WindowPlacementKeeper(this);
        StateChanged += (_, _) => { if (WindowState != WindowState.Minimized) _stateBeforeMinimize = WindowState; };
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _deviceWatcher?.Dispose();
            _hotkeys.Dispose();
            _engine.Dispose();
            _tray.Dispose();
            Application.Current.Shutdown();
        };
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    // ---------- Fenêtre et zone de notification ----------

    /// <summary>Faut-il rester caché au démarrage automatique ?</summary>
    public bool StartMinimizedSetting => _config.StartMinimized;

    private WindowPlacementKeeper? _placement;
    private WindowState _stateBeforeMinimize = WindowState.Normal;

    public void ShowFromTray()
    {
        Show();
        // Réduite : on la rend telle qu'elle était avant (agrandie ou fenêtrée).
        if (WindowState == WindowState.Minimized) WindowState = _stateBeforeMinimize;
        Activate();
        ThemeManager.ApplyTitleBar(this);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _placement?.Save();
        if (_quitting || !_config.CloseToTray) { _quitting = true; return; }
        e.Cancel = true;
        Hide();
        if (!_config.TrayHintShown)
        {
            _tray.Notify("Echobox continue de tourner",
                         "Ta voix et les sons passent toujours dans Discord. Clic droit sur cette icône pour quitter.");
            _config.TrayHintShown = true;
            ConfigStore.Save(_config);
        }
    }

    private void Quit()
    {
        _quitting = true;
        Close();
        Application.Current.Shutdown();
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (SoundsPage == null || SettingsPage == null || VoicePage == null) return; // pendant InitializeComponent
        SoundsPage.Visibility = sender == NavSounds ? Visibility.Visible : Visibility.Collapsed;
        VoicePage.Visibility = sender == NavVoice ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = sender == NavSettings ? Visibility.Visible : Visibility.Collapsed;
        if (sender == NavVoice) UpdateVoiceEffectUi();
    }

    // ---------- Périphériques ----------

    private void FillDeviceLists()
    {
        var none = new DeviceInfo(null, "(aucun)");
        var inputs = AudioEngine.ListDevices(DataFlow.Capture);
        var outputs = AudioEngine.ListDevices(DataFlow.Render);

        // Le micro par défaut affiché par Windows (rôle « Console »), jamais le câble virtuel.
        string? DefaultRealMic()
        {
            var id = AudioEngine.DefaultDeviceId(DataFlow.Capture, Role.Console);
            var dev = inputs.FirstOrDefault(d => d.Id == id);
            return dev != null && !AudioEngine.IsVirtualCableOutput(dev.Name)
                ? dev.Id
                : inputs.FirstOrDefault(d => !AudioEngine.IsVirtualCableOutput(d.Name))?.Id;
        }

        // Correction des anciennes versions qui pouvaient choisir « CABLE Output » comme vrai micro.
        var savedInput = inputs.FirstOrDefault(d => d.Id == _config.InputDeviceId);
        if (_config.DevicesInitialized && savedInput != null && AudioEngine.IsVirtualCableOutput(savedInput.Name))
        {
            _config.InputDeviceId = DefaultRealMic();
            ConfigStore.Save(_config);
        }

        // Premier lancement : choix automatiques.
        if (!_config.DevicesInitialized)
        {
            _config.InputDeviceId = DefaultRealMic();
            _config.VirtualMicDeviceId = outputs.FirstOrDefault(d => AudioEngine.IsVirtualCableInput(d.Name))?.Id;
            var defaultOut = AudioEngine.DefaultDeviceId(DataFlow.Render, Role.Console);
            _config.MonitorDeviceId = defaultOut != _config.VirtualMicDeviceId
                ? defaultOut
                : outputs.FirstOrDefault(d => !AudioEngine.IsVirtualCableInput(d.Name))?.Id;
            _config.DevicesInitialized = true;
            ConfigStore.Save(_config);
        }

        var wasLoading = _loading;
        _loading = true; // pas de Device_Changed pendant qu'on remplit les listes
        Fill(InputCombo, inputs, none, _config.InputDeviceId);
        Fill(VirtualCombo, outputs, none, _config.VirtualMicDeviceId);
        Fill(MonitorCombo, outputs, none, _config.MonitorDeviceId);
        _loading = wasLoading;
    }

    /// <summary>
    /// Remplit une liste. Si le périphérique enregistré est absent (casque éteint…), il reste
    /// affiché comme « déconnecté » et l'appli le reprendra dès qu'il revient.
    /// </summary>
    private static void Fill(ComboBox combo, List<DeviceInfo> devices, DeviceInfo none, string? selectedId)
    {
        var list = new List<DeviceInfo> { none };
        list.AddRange(devices);
        var selected = list.FirstOrDefault(d => d.Id == selectedId);
        if (selected == null && selectedId != null)
        {
            selected = new DeviceInfo(selectedId, "Périphérique déconnecté (en attente)");
            list.Add(selected);
        }
        combo.ItemsSource = list;
        combo.SelectedItem = selected ?? none;
    }

    private void Device_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _config.InputDeviceId = (InputCombo.SelectedItem as DeviceInfo)?.Id;
        _config.VirtualMicDeviceId = (VirtualCombo.SelectedItem as DeviceInfo)?.Id;
        _config.MonitorDeviceId = (MonitorCombo.SelectedItem as DeviceInfo)?.Id;
        ConfigStore.Save(_config);
        RestartEngine();
    }

    private void RestartEngine()
    {
        _engine.Start(_config.InputDeviceId, _config.VirtualMicDeviceId, _config.MonitorDeviceId,
                      _config.MicVolume, _config.SoundsToMicVolume, _config.MonitorVolume);
        if (IsHealthy()) _retryDelaySeconds = 5;
        UpdateStatus();
        UpdateVoiceEffectUi();
    }

    private bool IsHealthy() =>
        !_engine.Faulted &&
        (_config.VirtualMicDeviceId == null || _engine.VirtualMicActive) &&
        (_config.MonitorDeviceId == null || _engine.MonitorActive) &&
        (_config.InputDeviceId == null || _config.VirtualMicDeviceId == null || _engine.CaptureActive);

    // ---------- Surveillance (pour que tout marche sans y penser) ----------

    private void OnDevicesChanged()
    {
        FillDeviceLists();
        CheckHealth(force: false);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        // Au réveil, les périphériques mettent quelques secondes à revenir.
        Dispatcher.BeginInvoke(() =>
        {
            _forceRestart = true;
            _nextRetry = DateTime.Now.AddSeconds(3);
        });
    }

    /// <summary>
    /// Relance l'audio si un flux s'est arrêté ou si un périphérique choisi est de retour.
    /// Si ça échoue encore, on attend de plus en plus longtemps (5 s, 10 s, 20 s… 60 s max).
    /// </summary>
    private void CheckHealth(bool force)
    {
        if (DateTime.Now < _nextRetry && !force) return;
        var needed = _forceRestart || _engine.Faulted || DeviceBackButPathDown();
        if (!needed) return;

        _forceRestart = false;
        RestartEngine();
        if (IsHealthy())
        {
            _retryDelaySeconds = 5;
            _nextRetry = DateTime.MinValue;
        }
        else
        {
            _nextRetry = DateTime.Now.AddSeconds(_retryDelaySeconds);
            _retryDelaySeconds = Math.Min(60, _retryDelaySeconds * 2);
        }
    }

    private bool DeviceBackButPathDown()
    {
        var outs = AudioEngine.ListDevices(DataFlow.Render).Select(d => d.Id).ToHashSet();
        var ins = AudioEngine.ListDevices(DataFlow.Capture).Select(d => d.Id).ToHashSet();
        if (_config.VirtualMicDeviceId != null && !_engine.VirtualMicActive && outs.Contains(_config.VirtualMicDeviceId)) return true;
        if (_config.MonitorDeviceId != null && !_engine.MonitorActive && outs.Contains(_config.MonitorDeviceId)) return true;
        if (_config.InputDeviceId != null && _engine.VirtualMicActive && !_engine.CaptureActive && ins.Contains(_config.InputDeviceId)) return true;
        return false;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        // En revenant sur la fenêtre (par exemple après les paramètres Windows), on revérifie tout.
        if (!_loading)
        {
            FillDeviceLists();
            if (!IsHealthy()) CheckHealth(force: true);
            else UpdateStatus();
        }
    }

    // ---------- État affiché ----------

    private void UpdateStatus()
    {
        var warnings = new List<string>(_engine.Warnings);
        var inputName = (InputCombo.SelectedItem as DeviceInfo)?.Name ?? "";
        if (AudioEngine.IsVirtualCableOutput(inputName))
            warnings.Add("« Mon vrai micro » est le câble virtuel, cela crée une boucle. Choisis ton vrai micro dans Paramètres.");
        if (_config.VirtualMicDeviceId != null && _config.VirtualMicDeviceId == _config.MonitorDeviceId)
            warnings.Add("Micro virtuel et casque sont le même périphérique.");
        if (_hotkeyConflicts.Count > 0)
            warnings.Add($"{_hotkeyConflicts.Count} raccourci(s) déjà utilisé(s) par une autre application (en rouge).");

        // On regarde le rôle « Console », celui qu'affichent les paramètres Son de Windows.
        var cableIsDefaultOut = IsCable(DataFlow.Render, Role.Console, AudioEngine.IsVirtualCableInput);
        var cableIsDefaultIn = IsCable(DataFlow.Capture, Role.Console, AudioEngine.IsVirtualCableOutput);
        if (cableIsDefaultOut)
            warnings.Insert(0, "Windows envoie tout le son du PC dans « CABLE Input » : tu n'entends plus rien et tes amis entendent ton PC. Choisis ton casque comme sortie Windows.");
        if (cableIsDefaultIn)
            warnings.Insert(0, "« CABLE Output » est l'entrée par défaut de Windows : remets ton vrai micro comme entrée.");
        var monitorName = (MonitorCombo.SelectedItem as DeviceInfo)?.Name ?? "";
        if (AudioEngine.IsVirtualCableInput(monitorName))
            warnings.Add("« Retour des sons » est le câble virtuel, choisis ton casque.");
        SoundSettingsButton.Visibility = cableIsDefaultOut || cableIsDefaultIn ? Visibility.Visible : Visibility.Collapsed;

        _warnings = warnings;
        if (!_infoTimer.IsEnabled)
        {
            if (warnings.Count > 0) ShowBanner(string.Join("\n", warnings), warning: true);
            else if (_pendingUpdate != null && !_updating) ShowBanner($"La version {_pendingUpdate.Version} d'Echobox est disponible.", warning: false);
            else ShowBanner(null, warning: true);
        }
        UpdateButton.Visibility = _pendingUpdate != null && warnings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Pastille d'état (barre latérale et zone de notification).
        var routing = _config.VirtualMicDeviceId != null && _engine.VirtualMicActive &&
                      (_config.InputDeviceId == null || _engine.CaptureActive);
        if (!routing)
        {
            StatusDot.Fill = Red;
            StatusShort.Text = "Discord ne reçoit rien";
            _tray.SetStatus("problème audio, ouvre l'appli");
        }
        else if (warnings.Count > 0)
        {
            StatusDot.Fill = Orange;
            StatusShort.Text = "Actif, à vérifier";
            _tray.SetStatus("active (à vérifier)");
        }
        else
        {
            StatusDot.Fill = Green;
            StatusShort.Text = "Actif";
            _tray.SetStatus("active");
        }
    }

    private void ShowBanner(string? text, bool warning)
    {
        if (text == null) { Banner.Visibility = Visibility.Collapsed; return; }
        Banner.Visibility = Visibility.Visible;
        StatusText.Text = text;
        var key = warning ? "Warning" : "Accent";
        Banner.SetResourceReference(Border.BorderBrushProperty, key);
        BannerIcon.SetResourceReference(TextBlock.ForegroundProperty, key);
        BannerIcon.Text = warning ? "" : "";
    }

    /// <summary>Message passager (import, erreur de lecture…), puis retour aux alertes.</summary>
    private void ShowInfo(string text)
    {
        ShowBanner(text, warning: false);
        _infoTimer.Stop();
        _infoTimer.Start();
    }

    private static bool IsCable(DataFlow flow, Role role, Func<string, bool> test)
    {
        var id = AudioEngine.DefaultDeviceId(flow, role);
        return id != null && AudioEngine.ListDevices(flow).Any(d => d.Id == id && test(d.Name));
    }

    private void SoundSettings_Click(object sender, RoutedEventArgs e) => OpenShell("ms-settings:sound");

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e) => OpenShell(ConfigStore.DataDir);

    private static void OpenShell(string target, string? program = null)
    {
        try
        {
            var psi = program == null
                ? new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }
                : new System.Diagnostics.ProcessStartInfo(program, target) { UseShellExecute = true };
            System.Diagnostics.Process.Start(psi);
        }
        catch { }
    }

    // ---------- Minuteries : vu-mètres, son en cours, surveillance ----------

    private void StartTimers()
    {
        double mic = 0, outp = 0;
        var fast = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        int tick = 0;
        fast.Tick += (_, _) =>
        {
            tick++;
            if (IsVisible)
            {
                // Montée immédiate, retombée progressive.
                mic = Math.Max(_engine.MicPeak, mic * 0.85);
                outp = Math.Max(_engine.VirtualOutPeak, outp * 0.85);
                MicMeter.Value = Math.Min(1, mic);
                OutMeter.Value = Math.Min(1, outp);
                if (tick % 2 == 0)
                {
                    var playing = _engine.PlayingIds();
                    foreach (var t in _tiles) t.IsPlaying = playing.Contains(t.Item.Id);
                }
            }
            if (tick % 40 == 0) CheckHealth(force: false); // toutes les 2 s
            if (tick % 20 == 0 && IsVisible) UpdateClipoStatus();
        };
        fast.Start();
    }

    private void UpdateClipoStatus()
    {
        if (_clipo == null) return;
        var connected = _clipo.Connected;
        var voice = _clipoVoice?.Connected == true;
        ClipoDot.Fill = connected || voice ? Green : (Brush)FindResource("Muted");
        ClipoStatus.Text = connected && voice
            ? "Clipo est connecté : piste « Soundboard » (sons seuls) et piste « Micro » (ta voix nettoyée)."
            : connected
            ? "Clipo est connecté : ta piste « Soundboard » reçoit les sons, sans ta voix. Pour la voix nettoyée, mets Clipo à jour (1.4.4 ou plus)."
            : voice
            ? "Clipo est connecté : ta piste « Micro » reçoit ta voix nettoyée."
            : _engine.VirtualMicActive
                ? "En attente de Clipo (il se connecte tout seul quand il est ouvert)."
                : "Indisponible : le micro virtuel (CABLE Input) n'est pas actif.";
    }

    // ---------- Volumes ----------

    private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _config.MicVolume = (float)MicVolSlider.Value;
        _config.SoundsToMicVolume = (float)SndVolSlider.Value;
        _config.MonitorVolume = (float)MonVolSlider.Value;
        _engine.SetMicVolume(_config.MicVolume);
        _engine.SetSoundsToMicVolume(_config.SoundsToMicVolume);
        _engine.SetMonitorVolume(_config.MonitorVolume);
        UpdateVolumeLabels();
        ConfigStore.Save(_config);
    }

    private void UpdateVolumeLabels()
    {
        MicVolLabel.Text = $"Ma voix · {MicVolSlider.Value:P0}";
        SndVolLabel.Text = $"Sons vers Discord · {SndVolSlider.Value:P0}";
        MonVolLabel.Text = $"Sons dans le casque · {MonVolSlider.Value:P0}";
    }

    // ---------- Voix et mixage ----------

    private void InitMixControls()
    {
        NoiseSuppressionCheck.IsChecked = _config.NoiseSuppression;
        NoiseGateCheck.IsChecked = _config.NoiseGate;
        GateSlider.Value = _config.NoiseGateThresholdDb;
        DuckingCheck.IsChecked = _config.Ducking;
        DuckSlider.Value = _config.DuckingDb;
        LimiterCheck.IsChecked = _config.Limiter;
        NoiseLevelCombo.Items.Clear();
        foreach (var (level, label) in new[]
        {
            (NoiseReductionLevel.Light, "Légère · RNNoise seul"),
            (NoiseReductionLevel.Normal, "Normale · souffle baissé entre les phrases (conseillé)"),
            (NoiseReductionLevel.Strong, "Forte · double passe, silence entre les phrases"),
        })
        {
            var item = new ComboBoxItem { Content = label, Tag = level };
            NoiseLevelCombo.Items.Add(item);
            if ((int)level == _config.NoiseReductionLevel) NoiseLevelCombo.SelectedItem = item;
        }
        if (NoiseLevelCombo.SelectedItem == null) NoiseLevelCombo.SelectedIndex = (int)NoiseReductionLevel.Normal;
        if (!AudioEngine.NoiseSuppressionAvailable)
        {
            NoiseSuppressionCheck.IsEnabled = false;
            NoiseSuppressionCaption.Text = "Indisponible : le fichier rnnoise.dll manque à côté d'Echobox.exe. Réinstalle la dernière version depuis GitHub.";
        }

        LoudnessTargetCombo.Items.Clear();
        foreach (var t in Loudness.Targets)
        {
            var label = t switch
            {
                -14 => "−14 LUFS · fort",
                -18 => "−18 LUFS · conseillé avec la voix",
                -23 => "−23 LUFS · doux (EBU R128)",
                _ => $"{t} LUFS".Replace("-", "−")
            };
            var item = new ComboBoxItem { Content = label, Tag = t };
            LoudnessTargetCombo.Items.Add(item);
            if (t == _config.LoudnessTarget) LoudnessTargetCombo.SelectedItem = item;
        }
        if (LoudnessTargetCombo.SelectedItem == null)
            LoudnessTargetCombo.SelectedIndex = Array.IndexOf(Loudness.Targets, Loudness.DefaultTarget);
        ApplyMixSettings();
    }

    private void ApplyMixSettings()
    {
        var m = _engine.Settings;
        m.NoiseSuppression = _config.NoiseSuppression;
        m.NoiseReductionLevel = Enum.IsDefined(typeof(NoiseReductionLevel), _config.NoiseReductionLevel)
            ? (NoiseReductionLevel)_config.NoiseReductionLevel
            : NoiseReductionLevel.Normal;
        m.NoiseGate = _config.NoiseGate;
        m.GateThresholdDb = _config.NoiseGateThresholdDb;
        m.Ducking = _config.Ducking;
        m.DuckingDb = _config.DuckingDb;
        m.Limiter = _config.Limiter;
        GateLabel.Text = $"Seuil : {_config.NoiseGateThresholdDb:0} dB";
        DuckLabel.Text = $"Baisse : {_config.DuckingDb:0} dB";
        GatePanel.IsEnabled = _config.NoiseGate;
        bool denoiseOn = _config.NoiseSuppression && AudioEngine.NoiseSuppressionAvailable;
        NoiseLevelPanel.IsEnabled = denoiseOn;
        NoiseLevelPanel.Opacity = denoiseOn ? 1 : 0.45;
        DuckPanel.IsEnabled = _config.Ducking;
        GatePanel.Opacity = _config.NoiseGate ? 1 : 0.45;
        DuckPanel.Opacity = _config.Ducking ? 1 : 0.45;
    }

    private void Mix_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _config.NoiseSuppression = NoiseSuppressionCheck.IsChecked == true;
        _config.NoiseGate = NoiseGateCheck.IsChecked == true;
        _config.Ducking = DuckingCheck.IsChecked == true;
        _config.Limiter = LimiterCheck.IsChecked == true;
        ApplyMixSettings();
        ConfigStore.Save(_config);
    }

    private void NoiseLevel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || NoiseLevelCombo.SelectedItem is not ComboBoxItem { Tag: NoiseReductionLevel level }) return;
        _config.NoiseReductionLevel = (int)level;
        ApplyMixSettings();
        ConfigStore.Save(_config);
    }

    private void MixSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _config.NoiseGateThresholdDb = (float)GateSlider.Value;
        _config.DuckingDb = (float)DuckSlider.Value;
        ApplyMixSettings();
        ConfigStore.Save(_config);
    }

    // ---------- Volume perçu des sons ----------

    private void LoudnessTarget_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LoudnessTargetCombo.SelectedItem is not ComboBoxItem { Tag: int t }) return;
        _config.LoudnessTarget = t;
        ConfigStore.Save(_config);
        RefreshTiles();
    }

    private bool _measuring;

    /// <summary>Mesure en arrière-plan les sons pas encore mesurés (import, rognage modifié, ancienne version).</summary>
    private void MeasureMissingInBackground()
    {
        if (_measuring) return;
        var todo = _config.Sounds.Where(s => !s.MeasurementValid).Select(s => (s, s.TrimStartMs, s.TrimEndMs, s.TrimKey)).ToList();
        if (todo.Count == 0) return;
        _measuring = true;
        Task.Run(() =>
        {
            var results = new List<(SoundItem item, LoudnessInfo m, string key)>();
            foreach (var (s, start, end, key) in todo)
            {
                if (TryLoad(s) is { } sound)
                {
                    try { results.Add((s, sound.MeasureLoudness(start, end), key)); } catch { }
                }
            }
            Dispatcher.BeginInvoke(() =>
            {
                _measuring = false;
                foreach (var (s, m, key) in results.Where(r => r.item.TrimKey == r.key))
                    StoreMeasurement(s, m, key);
                if (results.Count > 0) { ConfigStore.Save(_config); RefreshTiles(); }
            });
        });
    }

    private static void StoreMeasurement(SoundItem s, LoudnessInfo m, string key)
    {
        s.MeasuredLufs = m.Lufs;
        s.MeasuredPeakDb = m.PeakDb;
        s.MeasuredFor = key;
    }

    private async void NormalizeAll_Click(object sender, RoutedEventArgs e)
    {
        if (_config.Sounds.Count == 0) { NormalizeStatus.Text = "Aucun son à normaliser."; return; }
        var target = _config.LoudnessTarget;
        if (MessageBox.Show(this,
                $"Régler le volume de tous les sons pour qu'ils paraissent aussi forts les uns que les autres ({target} LUFS) ?\n\n" +
                "Le volume de chaque son est remplacé ; le rognage et les fichiers ne changent pas.",
                "Echobox", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        NormalizeAllButton.IsEnabled = false;
        NormalizeStatus.Text = "Mesure des sons…";
        var items = _config.Sounds.Select(s => (s, s.TrimStartMs, s.TrimEndMs, s.TrimKey)).ToList();
        var results = await Task.Run(() => items.Select(x =>
        {
            LoudnessInfo? m = null;
            if (TryLoad(x.s) is { } sound) { try { m = sound.MeasureLoudness(x.TrimStartMs, x.TrimEndMs); } catch { } }
            return (x.s, m, x.TrimKey);
        }).ToList());

        int done = 0, limited = 0, failed = 0, silent = 0;
        foreach (var (s, m, key) in results)
        {
            if (m is not { } mm || s.TrimKey != key) { failed++; continue; }
            StoreMeasurement(s, mm, key);
            if (mm.IsSilent) { silent++; continue; }
            s.Volume = (float)Loudness.GainFor(mm, target, SoundEditWindow.MaxVolume, out var lim);
            done++;
            if (lim) limited++;
        }
        ConfigStore.Save(_config);
        RefreshTiles();
        NormalizeAllButton.IsEnabled = true;

        var msg = $"{done} son{(done > 1 ? "s" : "")} réglé{(done > 1 ? "s" : "")} sur {target} LUFS.";
        if (limited > 0) msg += $" {limited} n'y arrive{(limited > 1 ? "nt" : "")} pas sans saturer et reste{(limited > 1 ? "nt" : "")} un peu en dessous (voir le détail sur la tuile).";
        if (silent > 0) msg += $" {silent} silencieux ignoré{(silent > 1 ? "s" : "")}.";
        if (failed > 0) msg += $" {failed} illisible{(failed > 1 ? "s" : "")}.";
        NormalizeStatus.Text = msg;
    }

    // ---------- Apparence ----------

    private void BuildAppearanceChoices()
    {
        ThemePanel.Children.Clear();
        foreach (var t in ThemeManager.Themes)
        {
            var preview = new Border
            {
                Width = 120, Height = 66, CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(ThemeManager.ParseColor(t.Bg)),
                BorderBrush = new SolidColorBrush(ThemeManager.ParseColor(t.Stroke)), BorderThickness = new Thickness(1)
            };
            var inner = new Grid();
            inner.Children.Add(new Border
            {
                Width = 26, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(8, 0, 0, 8),
                Background = new SolidColorBrush(ThemeManager.ParseColor(t.Sidebar))
            });
            inner.Children.Add(new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(6), Margin = new Thickness(36, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(ThemeManager.ParseColor(t.Panel))
            });
            inner.Children.Add(new Ellipse
            {
                Width = 12, Height = 12, Margin = new Thickness(0, 0, 10, 0), HorizontalAlignment = HorizontalAlignment.Right,
                Fill = new SolidColorBrush(ThemeManager.ParseColor(t.Accent))
            });
            preview.Child = inner;
            var content = new StackPanel();
            content.Children.Add(preview);
            content.Children.Add(new TextBlock { Text = t.Label, Margin = new Thickness(2, 8, 0, 0) });
            var key = t.Key;
            ThemePanel.Children.Add(Choice("Theme", content, _config.Theme == key, () => { _config.Theme = key; ApplyAppearance(); }));
        }

        AccentPanel.Children.Clear();
        foreach (var a in ThemeManager.Accents)
        {
            var hex = a.Color == "" ? ThemeManager.Find(_config.Theme).Accent : a.Color;
            var swatch = new Grid { Width = 26, Height = 26 };
            swatch.Children.Add(new Ellipse { Fill = new SolidColorBrush(ThemeManager.ParseColor(hex)) });
            if (a.Color == "")
                swatch.Children.Add(new TextBlock { Text = "A", FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                                                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            var key = a.Key;
            var rb = Choice("Accent", swatch, _config.Accent == key, () => { _config.Accent = key; ApplyAppearance(); });
            rb.Padding = new Thickness(0);
            rb.ToolTip = a.Label;
            AccentPanel.Children.Add(rb);
        }

        LayoutPanel.Children.Clear();
        foreach (var (key, glyph, label) in new[] { ("large", "", "Grandes tuiles"), ("compact", "", "Tuiles compactes"), ("list", "", "Liste") })
        {
            var content = new StackPanel { Width = 110 };
            content.Children.Add(new TextBlock { Text = glyph, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center,
                                                 FontFamily = (FontFamily)FindResource("IconFont"), Margin = new Thickness(0, 4, 0, 8) });
            content.Children.Add(new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Center });
            var k = key;
            LayoutPanel.Children.Add(Choice("Layout", content, _config.Layout == k, () => { _config.Layout = k; ConfigStore.Save(_config); ApplyLayout(); }));
        }
    }

    private RadioButton Choice(string group, object content, bool isChecked, Action onChecked)
    {
        var rb = new RadioButton
        {
            Style = (Style)FindResource("ChoiceCard"),
            GroupName = group,
            Content = content,
            IsChecked = isChecked
        };
        rb.Checked += (_, _) => { if (!_loading) onChecked(); };
        return rb;
    }

    private void ApplyAppearance()
    {
        ConfigStore.Save(_config);
        ThemeManager.Apply(_config.Theme, _config.Accent);
        var wasLoading = _loading;
        _loading = true;
        BuildAppearanceChoices(); // la pastille « couleur du thème » change avec le thème
        _loading = wasLoading;
        RefreshTiles();
        UpdateStatus();
    }

    private void ApplyLayout()
    {
        var (template, panel) = _config.Layout switch
        {
            "compact" => ("TileCompact", "WrapItems"),
            "list" => ("TileList", "StackItems"),
            _ => ("TileLarge", "WrapItems")
        };
        Tiles.ItemTemplate = (DataTemplate)FindResource(template);
        Tiles.ItemsPanel = (ItemsPanelTemplate)FindResource(panel);
    }

    // ---------- Mises à jour ----------

    private UpdateInfo? _pendingUpdate;
    private bool _updating;

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updating) return;
        CheckUpdatesButton.IsEnabled = false;
        UpdateStatusText.Text = "Recherche de mise à jour…";
        try
        {
            var info = await Updater.CheckAsync();
            if (info == null)
            {
                UpdateStatusText.Text = $"Version {Updater.DisplayVersion} : tu as la dernière version (vérifié à {DateTime.Now:HH:mm}).";
                if (manual) ShowInfo("Echobox est à jour.");
                return;
            }
            _pendingUpdate = info;
            UpdateStatusText.Text = $"Version {info.Version} disponible (tu as la {Updater.DisplayVersion}).";
            // Version de test d'une pull request : on propose la mise à jour sans l'installer d'office.
            if (_config.AutoUpdate && !manual && Updater.TestBuild == null)
            {
                await InstallUpdateAsync(info);
                return;
            }
            ShowUpdateBanner(info);
            if (!IsVisible) _tray.Notify("Mise à jour disponible", $"La version {info.Version} d'Echobox est prête à être installée.");
        }
        catch (Exception ex)
        {
            // Pas de réseau, GitHub indisponible… On réessaiera au prochain démarrage.
            UpdateStatusText.Text = $"Version {Updater.CurrentVersion}. Vérification impossible pour le moment ({ex.Message}).";
            if (manual) ShowInfo("Impossible de vérifier les mises à jour pour le moment.");
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void ShowUpdateBanner(UpdateInfo info)
    {
        _infoTimer.Stop();
        ShowBanner($"La version {info.Version} d'Echobox est disponible.", warning: false);
        UpdateButton.Visibility = Visibility.Visible;
    }

    private async Task InstallUpdateAsync(UpdateInfo info)
    {
        if (_updating) return;
        _updating = true;
        UpdateButton.IsEnabled = false;
        CheckUpdatesButton.IsEnabled = false;
        UpdateStatusText.Text = $"Téléchargement de la version {info.Version}…";
        if (IsVisible) ShowBanner($"Téléchargement de la version {info.Version}…", warning: false);
        try
        {
            var files = await Updater.DownloadAsync(info);
            UpdateStatusText.Text = "Installation…";
            Updater.InstallAndRestart(files, startHidden: !IsVisible);
            Quit();
        }
        catch (Exception ex)
        {
            _updating = false;
            UpdateButton.IsEnabled = true;
            CheckUpdatesButton.IsEnabled = true;
            UpdateStatusText.Text = $"La mise à jour a échoué : {ex.Message}. La version actuelle continue de fonctionner.";
            ShowInfo("La mise à jour a échoué. La version actuelle continue de fonctionner.");
            _tray.Notify("Mise à jour impossible", ex.Message);
        }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesAsync(manual: true);
        if (_pendingUpdate != null && !_updating &&
            MessageBox.Show(this, $"La version {_pendingUpdate.Version} est disponible. L'installer maintenant ?\nEchobox redémarrera (2 à 3 secondes).",
                            "Mise à jour", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            await InstallUpdateAsync(_pendingUpdate);
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate != null) await InstallUpdateAsync(_pendingUpdate);
    }

    private void AutoUpdate_Changed(object sender, RoutedEventArgs e)
    {
        _config.AutoUpdate = AutoUpdateCheck.IsChecked == true;
        ConfigStore.Save(_config);
    }

    /// <summary>Appelé au premier lancement après une mise à jour.</summary>
    public void NotifyUpdated() =>
        _tray.Notify("Echobox mis à jour", $"Tu utilises maintenant la version {Updater.CurrentVersion}.");

    // ---------- Sauvegarde : export / import ----------

    /// <summary>Argument de relance après un import (attend la fermeture de l'instance précédente).</summary>
    public const string ImportedArg = "--imported";

    public void NotifyImported() =>
        _tray.Notify("Sauvegarde importée", $"{_config.Sounds.Count} son(s) dans Echobox.");

    private void ExportBackup_Click(object sender, RoutedEventArgs e) => OpenExport(null);

    /// <summary>Menu d'une tuile : exporter ce son seul, pour le partager.</summary>
    private void ShareSound_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } s) OpenExport(new[] { s.Id });
    }

    private void OpenExport(IReadOnlyCollection<string>? preselected)
    {
        var choice = new ExportBackupWindow(_config, preselected) { Owner = this };
        if (choice.ShowDialog() != true) return;
        var options = choice.Options;
        var settings = (options.Parts & BackupParts.Settings) != 0;

        var dlg = new SaveFileDialog
        {
            Title = settings ? "Exporter les sons et réglages d'Echobox" : "Exporter des sons d'Echobox",
            FileName = Backup.SuggestFileName(_config, options),
            DefaultExt = ".zip",
            Filter = "Archive Echobox (*.zip)|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var count = Backup.Export(_config, dlg.FileName, options);
            Mouse.OverrideCursor = null;
            var what = settings ? $"{count} son(s) et les réglages choisis" : $"{count} son(s)";
            BackupStatus.Text = $"{what} exporté(s) dans {dlg.FileName}.";
            var next = settings
                ? "Sur l'autre PC : installe Echobox, puis Réglages → Sauvegarde → Importer."
                : "Envoie ce fichier à tes amis : dans Echobox, ils font Réglages → Sauvegarde → Importer, ou le glissent sur la fenêtre.";
            if (MessageBox.Show(this, $"{what} exporté(s) dans :\n{dlg.FileName}\n\n{next}\n\nOuvrir le dossier ?",
                    "Export terminé", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                OpenShell("/select,\"" + dlg.FileName + "\"", "explorer.exe");
        }
        catch (Exception ex)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(this, "L'export a échoué : " + ex.Message, "Echobox", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Importer une sauvegarde ou des sons Echobox",
            Filter = "Archive Echobox (*.zip)|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dlg.ShowDialog(this) == true) ImportArchive(dlg.FileName);
    }

    /// <summary>Importe une archive exportée par Echobox (bouton Importer, ou .zip glissé sur la fenêtre).</summary>
    private void ImportArchive(string path)
    {
        BackupContents backup;
        try { backup = Backup.Read(path); }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Impossible de lire ce fichier : " + ex.Message, "Echobox", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        ImportOptions options;
        AppConfig result;
        ImportReport report;
        using (backup)
        {
            var choice = new ImportBackupWindow(backup, _config.Sounds.Count) { Owner = this };
            if (choice.ShowDialog() != true) return;
            options = choice.Options;
            if (options.Parts.HasFlag(BackupParts.Sounds) && options.ReplaceSounds && _config.Sounds.Count > 0 &&
                MessageBox.Show(this, $"Tes {_config.Sounds.Count} son(s) actuel(s) seront remplacés.\n" +
                                      "Une copie de secours est faite avant. Continuer ?",
                                "Remplacer les sons", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                _engine.StopAll();
                (result, report) = Backup.Import(_config, backup, options);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "L'import a échoué : " + ex.Message + "\n\nTes sons et réglages actuels n'ont pas été modifiés.",
                                "Echobox", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            finally { Mouse.OverrideCursor = null; }
        }

        var lines = new List<string>();
        if (report.Imported.HasFlag(BackupParts.Sounds))
        {
            lines.Add($"{report.Added} son(s) importé(s).");
            if (report.AlreadyPresent > 0) lines.Add($"{report.AlreadyPresent} son(s) déjà présent(s), non dupliqué(s).");
            if (report.HotkeysDropped > 0) lines.Add($"{report.HotkeysDropped} raccourci(s) déjà utilisé(s) ici, non repris : à redéfinir.");
        }
        var settings = new List<string>();
        if (report.Imported.HasFlag(BackupParts.Audio)) settings.Add("audio et voix");
        if (report.Imported.HasFlag(BackupParts.Shortcuts)) settings.Add("raccourcis");
        if (report.Imported.HasFlag(BackupParts.Appearance)) settings.Add("apparence et démarrage");
        if (settings.Count > 0) lines.Add("Réglages importés : " + string.Join(", ", settings) + ".");
        if (report.DevicesNotFound > 0)
            lines.Add($"{report.DevicesNotFound} périphérique(s) audio absent(s) de ce PC : vérifie la page Réglages.");

        if (!options.NeedsRestart)
        {
            // Sons seulement : appliqués tout de suite, sans redémarrer.
            _config.Sounds = result.Sounds;
            foreach (var id in _cache.Keys.Where(id => _config.Sounds.All(s => s.Id != id)).ToList())
                _cache.TryRemove(id, out _);
            foreach (var s in _config.Sounds.ToList()) Task.Run(() => TryLoad(s));
            RegisterHotkeys();
            RefreshTiles();
            MeasureMissingInBackground();
            NavSounds.IsChecked = true;
            ShowInfo(string.Join(" ", lines));
            return;
        }

        // Des réglages changent : l'instance actuelle ne doit plus rien écrire, puis elle redémarre.
        ConfigStore.Frozen = true;
        lines.Add("");
        lines.Add($"Copie de secours de l'état précédent : {report.SafetyCopy}");
        lines.Add("");
        lines.Add("Echobox va redémarrer pour appliquer l'import.");
        MessageBox.Show(this, string.Join("\n", lines), "Import terminé", MessageBoxButton.OK, MessageBoxImage.Information);
        RestartAfterImport();
    }

    private void RestartAfterImport()
    {
        try
        {
            var exe = Environment.ProcessPath!;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, ImportedArg)
                { UseShellExecute = false, WorkingDirectory = System.IO.Path.GetDirectoryName(exe)! });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Relance impossible (" + ex.Message + "). Relance Echobox à la main.", "Echobox",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Quit();
    }

    // ---------- Démarrage ----------

    private void Startup_Changed(object sender, RoutedEventArgs e)
    {
        _config.AutoStart = AutoStartCheck.IsChecked == true;
        _config.StartMinimized = StartMinimizedCheck.IsChecked == true;
        _config.CloseToTray = CloseToTrayCheck.IsChecked == true;
        AutoStart.Set(_config.AutoStart);
        ConfigStore.Save(_config);
    }

    // ---------- Lecture ----------

    private CachedSound? TryLoad(SoundItem s)
    {
        if (_cache.TryGetValue(s.Id, out var cached)) return cached;
        try
        {
            var sound = new CachedSound(System.IO.Path.Combine(ConfigStore.SoundsDir, s.FileName));
            _cache[s.Id] = sound;
            return sound;
        }
        catch { return null; }
    }

    private void PlaySound(SoundItem s)
    {
        var sound = TryLoad(s);
        if (sound == null)
        {
            ShowInfo($"Impossible de lire « {s.Name} » (fichier manquant ou format non pris en charge).");
            return;
        }
        _engine.Play(s.Id, sound, PlaybackOptions.From(s));
    }

    private void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is SoundTile t) PlaySound(t.Item);
    }

    private void StopAll_Click(object sender, RoutedEventArgs e) => _engine.StopAll();

    // ---------- Import ----------

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Importer des sons",
            Multiselect = true,
            Filter = "Fichiers audio|" + string.Join(";", AudioExtensions.Select(x => "*" + x)) + "|Tous les fichiers|*.*"
        };
        if (dlg.ShowDialog(this) == true) ImportFiles(dlg.FileNames);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        // Une archive Echobox (sons partagés par un ami, sauvegarde) glissée sur la fenêtre.
        var archive = files.FirstOrDefault(f => System.IO.Path.GetExtension(f).Equals(".zip", StringComparison.OrdinalIgnoreCase));
        if (archive != null) { ImportArchive(archive); return; }
        ImportFiles(files);
    }

    private void ImportFiles(IEnumerable<string> paths)
    {
        int added = 0, failed = 0;
        foreach (var path in paths)
        {
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (!AudioExtensions.Contains(ext)) { failed++; continue; }
            var item = new SoundItem { Name = System.IO.Path.GetFileNameWithoutExtension(path) };
            item.FileName = item.Id + ext;
            var dest = System.IO.Path.Combine(ConfigStore.SoundsDir, item.FileName);
            try
            {
                File.Copy(path, dest);
                if (TryLoad(item) == null) { File.Delete(dest); failed++; continue; }
                _config.Sounds.Add(item);
                added++;
            }
            catch { failed++; }
        }
        ConfigStore.Save(_config);
        RefreshTiles();
        NavSounds.IsChecked = true;
        ShowInfo($"{added} son(s) importé(s)" + (failed > 0 ? $", {failed} fichier(s) ignoré(s) (format non pris en charge)." : "."));
    }

    // ---------- Menu contextuel d'une tuile ----------

    private static SoundItem? ItemOf(object sender) => ((FrameworkElement)sender).DataContext is SoundTile t ? t.Item : null;

    private void SetHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } s) return;
        var dlg = new HotkeyCaptureWindow(s.Name) { Owner = this };
        _hotkeys.UnregisterAll(); // pour pouvoir saisir une combinaison déjà attribuée
        if (dlg.ShowDialog() == true)
        {
            if (dlg.Cleared) s.Hotkey = null;
            else if (dlg.Result != null)
            {
                // Une combinaison ne peut servir qu'à une seule action.
                foreach (var other in _config.Sounds.Where(o => o != s && dlg.Result.SameAs(o.Hotkey)))
                    other.Hotkey = null;
                if (dlg.Result.SameAs(_config.StopAllHotkey)) _config.StopAllHotkey = null;
                RemoveEffectHotkey(dlg.Result);
                s.Hotkey = dlg.Result;
            }
            ConfigStore.Save(_config);
        }
        RegisterHotkeys();
        RefreshTiles();
    }

    private void SetStopHotkey_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new HotkeyCaptureWindow("Tout arrêter") { Owner = this };
        _hotkeys.UnregisterAll();
        if (dlg.ShowDialog() == true)
        {
            if (dlg.Cleared) _config.StopAllHotkey = null;
            else if (dlg.Result != null)
            {
                foreach (var other in _config.Sounds.Where(o => dlg.Result.SameAs(o.Hotkey))) other.Hotkey = null;
                RemoveEffectHotkey(dlg.Result);
                _config.StopAllHotkey = dlg.Result;
            }
            ConfigStore.Save(_config);
        }
        RegisterHotkeys();
        RefreshTiles();
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } s) return;
        var sound = TryLoad(s);
        if (sound == null) { ShowInfo($"Impossible de lire « {s.Name} »."); return; }
        const string previewId = "__preview__";
        var dlg = new SoundEditWindow(s, sound, _config.LoudnessTarget,
            opts => _engine.Play(previewId, sound, opts, monitorOnly: true),
            () => _engine.StopSound(previewId)) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        s.Volume = dlg.Volume;
        s.TrimStartMs = dlg.TrimStartMs;
        s.TrimEndMs = dlg.TrimEndMs;
        if (dlg.Measured is { } m) StoreMeasurement(s, m, dlg.MeasuredFor);
        ConfigStore.Save(_config);
        RefreshTiles();
    }

    private void SetIcon_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } s) return;
        var dlg = new OpenFileDialog
        {
            Title = $"Icône pour « {s.Name} »",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico"
        };
        if (dlg.ShowDialog(this) != true) return;
        DeleteIconFile(s);
        s.IconFileName = s.Id + System.IO.Path.GetExtension(dlg.FileName).ToLowerInvariant();
        File.Copy(dlg.FileName, System.IO.Path.Combine(ConfigStore.IconsDir, s.IconFileName), true);
        ConfigStore.Save(_config);
        RefreshTiles();
    }

    private void ClearIcon_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } s) return;
        DeleteIconFile(s);
        s.IconFileName = null;
        ConfigStore.Save(_config);
        RefreshTiles();
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } s) return;
        var dlg = new TextPromptWindow("Renommer", s.Name) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        s.Name = dlg.Value;
        ConfigStore.Save(_config);
        RefreshTiles();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } s) return;
        if (MessageBox.Show(this, $"Supprimer « {s.Name} » ?", "Echobox",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _engine.StopSound(s.Id);
        _cache.TryRemove(s.Id, out _);
        _config.Sounds.Remove(s);
        try { File.Delete(System.IO.Path.Combine(ConfigStore.SoundsDir, s.FileName)); } catch { }
        DeleteIconFile(s);
        ConfigStore.Save(_config);
        RegisterHotkeys();
        RefreshTiles();
    }

    private static void DeleteIconFile(SoundItem s)
    {
        if (s.IconFileName == null) return;
        try { File.Delete(System.IO.Path.Combine(ConfigStore.IconsDir, s.IconFileName)); } catch { }
    }

    // ---------- Raccourcis globaux ----------

    private void RegisterHotkeys()
    {
        _hotkeys.UnregisterAll();
        _hotkeyConflicts.Clear();
        foreach (var s in _config.Sounds.Where(s => s.Hotkey != null))
        {
            var item = s;
            if (!_hotkeys.Register(s.Hotkey!, () => PlaySound(item)))
                _hotkeyConflicts.Add(s.Id);
        }
        if (_config.StopAllHotkey != null && !_hotkeys.Register(_config.StopAllHotkey, _engine.StopAll))
            _hotkeyConflicts.Add("stop");
        RegisterEffectHotkeys();

        StopAllText.Text = _config.StopAllHotkey == null ? "Tout arrêter" : $"Tout arrêter · {_config.StopAllHotkey}";
        StopHotkeyButton.Content = _config.StopAllHotkey?.ToString() ?? "Définir…";
        if (!_loading) UpdateStatus();
    }

    // ---------- Affichage ----------

    private void Search_Changed(object sender, TextChangedEventArgs e) => RefreshTiles();

    private void RefreshTiles()
    {
        var muted = (Brush)FindResource("Muted");
        var filter = SearchBox.Text.Trim();
        var playing = _engine.PlayingIds();
        _tiles = _config.Sounds
            .Select((s, i) => (s, i))
            .Where(x => filter.Length == 0 || x.s.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Select(x => new SoundTile
            {
                Item = x.s,
                Icon = LoadIcon(x.s),
                Color = new SolidColorBrush(Palette[x.i % Palette.Length]),
                HotkeyText = x.s.Hotkey == null ? "pas de raccourci"
                           : _hotkeyConflicts.Contains(x.s.Id) ? $"{x.s.Hotkey} (déjà pris)" : x.s.Hotkey.ToString(),
                HotkeyBrush = _hotkeyConflicts.Contains(x.s.Id) ? Red : muted,
                IsPlaying = playing.Contains(x.s.Id),
                TargetLufs = _config.LoudnessTarget
            }).ToList();
        Tiles.ItemsSource = _tiles;

        var n = _config.Sounds.Count;
        SoundCount.Text = n == 0 ? "Glisse des fichiers audio dans la fenêtre pour commencer"
                        : filter.Length > 0 ? $"{_tiles.Count} sur {n} sons"
                        : $"{n} son{(n > 1 ? "s" : "")} · clic pour jouer, clic droit pour modifier";
        MeasureMissingInBackground();
        EmptyHint.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHintText.Text = n == 0
            ? "Aucun son pour l'instant.\nGlisse des fichiers audio ici ou clique sur « Importer »."
            : "Aucun son ne correspond à la recherche.";
    }

    private static ImageSource? LoadIcon(SoundItem s)
    {
        if (s.IconFileName == null) return null;
        var path = System.IO.Path.Combine(ConfigStore.IconsDir, s.IconFileName);
        if (!File.Exists(path)) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad; // ne verrouille pas le fichier
            img.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            img.DecodePixelWidth = 176;
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }
}
