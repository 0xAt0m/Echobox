using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Echobox.Audio;

namespace Echobox;

/// <summary>
/// Édition non destructive d'un son : volume propre au son et rognage début / fin.
/// Le fichier importé n'est jamais modifié ; seuls les réglages sont enregistrés.
/// Le début et la fin se règlent au choix sur la forme d'onde (glisser, molette pour zoomer),
/// avec les curseurs, en tapant une valeur, ou au clavier (Maj / Ctrl + flèches).
/// </summary>
public sealed class SoundEditWindow : Window
{
    private const int WaveWidth = 560;
    private const int WaveHeight = 110;
    private const int MinLengthMs = 50;
    /// <summary>Pas des raccourcis clavier (Maj / Ctrl + flèche), et pas fin avec Alt en plus.</summary>
    private const int StepMs = 100, FineStepMs = 10;
    /// <summary>Plage affichée la plus courte au zoom maximal.</summary>
    private const double MinViewMs = 20;
    /// <summary>Distance (en pixels) à laquelle on attrape un repère début / fin.</summary>
    private const double GrabPx = 6;
    /// <summary>Volume maximal d'un son (400 % ≈ +12 dB).</summary>
    public const double MaxVolume = 4;

    private readonly CachedSound _sound;
    private readonly Action<PlaybackOptions> _preview;
    private readonly Action _stopPreview;
    private readonly int _durationMs;
    private readonly double _targetLufs;
    private readonly System.Windows.Threading.DispatcherTimer _measureTimer;
    private LoudnessInfo? _measured;
    private string? _measuredKey;

    private readonly Slider _volume, _start, _end;
    private readonly TextBox _startBox, _endBox;
    private readonly TextBlock _volumeLabel, _lengthLabel, _viewLabel, _levelLabel;
    private readonly Image _wave;
    private readonly Grid _waveArea;
    private readonly Rectangle _shadeLeft, _shadeRight, _hoverLine;
    private readonly FrameworkElement _startMarker, _endMarker;
    private readonly ScrollBar _scroll;
    private bool _updating;

    // Plage affichée de la forme d'onde (zoom) et pics de chaque colonne pour cette plage.
    private double _viewStart, _viewSpan;
    private float[] _min = [], _max = [];
    private (double start, double span, float gain)? _drawn;

    private enum Marker { None, Start, End }
    private Marker _drag;
    private double _dragOffsetMs;

    public float Volume => (float)_volume.Value;
    public int TrimStartMs => (int)_start.Value;
    /// <summary>null si la fin n'est pas rognée.</summary>
    public int? TrimEndMs => (int)_end.Value >= _durationMs ? null : (int)_end.Value;
    private string TrimKey => $"{TrimStartMs}:{TrimEndMs?.ToString() ?? "end"}";

    /// <summary>Mesure de la partie gardée (à 100 %), si elle correspond au rognage final.</summary>
    public LoudnessInfo? Measured => _measuredKey == TrimKey ? _measured : null;
    public string MeasuredFor => TrimKey;

    public SoundEditWindow(SoundItem item, CachedSound sound, double targetLufs, Action<PlaybackOptions> preview, Action stopPreview)
    {
        _sound = sound;
        _targetLufs = targetLufs;
        _measureTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _measureTimer.Tick += (_, _) => { _measureTimer.Stop(); MeasureNow(); RefreshLevel(); };
        _preview = preview;
        _stopPreview = stopPreview;
        var frames = sound.Samples.LongLength / sound.Format.Channels;
        _durationMs = (int)(frames * 1000 / sound.Format.SampleRate);
        _viewStart = 0;
        _viewSpan = Math.Max(1, _durationMs);

        Title = $"Modifier « {item.Name} »";
        Width = 620; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Icon = AppIcon.Image;
        Background = (Brush)Application.Current.Resources["Bg"];
        Foreground = (Brush)Application.Current.Resources["Fg"];
        var fg = (Brush)Application.Current.Resources["Fg"];
        var muted = (Brush)Application.Current.Resources["Muted"];
        var flat = (Style)Application.Current.Resources["FlatButton"];

        var root = new StackPanel { Margin = new Thickness(20) };

        // Forme d'onde + zones rognées assombries + repères début / fin qu'on attrape à la souris
        _wave = new Image { Width = WaveWidth, Height = WaveHeight, Stretch = Stretch.Fill, IsHitTestVisible = false };
        var shade = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0));
        _shadeLeft = new Rectangle { Fill = shade, Height = WaveHeight, IsHitTestVisible = false };
        _shadeRight = new Rectangle { Fill = shade, Height = WaveHeight, IsHitTestVisible = false };
        _hoverLine = new Rectangle { Fill = muted, Width = 1, Height = WaveHeight, Opacity = 0.7,
                                     IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _startMarker = MakeMarker(fg, tabOnRight: true);
        _endMarker = MakeMarker(fg, tabOnRight: false);
        var overlay = new Canvas { Width = WaveWidth, Height = WaveHeight, ClipToBounds = true, IsHitTestVisible = false };
        overlay.Children.Add(_shadeLeft);
        overlay.Children.Add(_shadeRight);
        overlay.Children.Add(_hoverLine);
        overlay.Children.Add(_startMarker);
        overlay.Children.Add(_endMarker);
        _waveArea = new Grid { Width = WaveWidth, Height = WaveHeight, HorizontalAlignment = HorizontalAlignment.Left,
                               Background = (Brush)Application.Current.Resources["Panel"], Focusable = true,
                               FocusVisualStyle = null, Cursor = Cursors.IBeam, ClipToBounds = true,
                               ToolTip = "Clic gauche : placer le début · clic droit : placer la fin\n" +
                                         "Glisser un repère pour le déplacer · molette : zoomer · Maj + molette : défiler" };
        ToolTipService.SetInitialShowDelay(_waveArea, 1200);
        _waveArea.Children.Add(_wave);
        _waveArea.Children.Add(overlay);
        _waveArea.MouseLeftButtonDown += (_, e) => BeginDrag(e, Marker.Start);
        _waveArea.MouseRightButtonDown += (_, e) => BeginDrag(e, Marker.End);
        _waveArea.MouseMove += Wave_MouseMove;
        _waveArea.MouseLeftButtonUp += (_, _) => EndDrag();
        _waveArea.MouseRightButtonUp += (_, e) => { EndDrag(); e.Handled = true; };
        _waveArea.LostMouseCapture += (_, _) => _drag = Marker.None;
        _waveArea.MouseLeave += (_, _) => { if (_drag == Marker.None) HideHover(); };
        _waveArea.MouseWheel += Wave_MouseWheel;
        root.Children.Add(_waveArea);

        // Barre de défilement quand on a zoomé
        _scroll = new ScrollBar { Orientation = Orientation.Horizontal, Width = WaveWidth, Height = 12,
                                  HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0),
                                  Minimum = 0, Visibility = Visibility.Hidden };
        _scroll.ValueChanged += (_, _) => { if (!_updating) { _viewStart = _scroll.Value; Refresh(); } };
        root.Children.Add(_scroll);

        var info = new DockPanel { Margin = new Thickness(0, 2, 0, 12), Width = WaveWidth, HorizontalAlignment = HorizontalAlignment.Left };
        _viewLabel = new TextBlock { Foreground = muted };
        DockPanel.SetDock(_viewLabel, Dock.Right);
        _lengthLabel = new TextBlock { Foreground = muted };
        info.Children.Add(_viewLabel);
        info.Children.Add(_lengthLabel);
        root.Children.Add(info);

        _levelLabel = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        root.Children.Add(_levelLabel);
        (_volumeLabel, _volume) = AddSlider(root, 0, MaxVolume, Math.Min(item.Volume, MaxVolume), 0.05);
        (_startBox, _start) = AddTrimRow(root, "Début", "Maj + ← / →", _durationMs, Math.Min(item.TrimStartMs, _durationMs), muted);
        (_endBox, _end) = AddTrimRow(root, "Fin", "Ctrl + ← / →", _durationMs, item.TrimEndMs is int e ? Math.Min(e, _durationMs) : _durationMs, muted);
        SetupTimeBox(_startBox, Marker.Start);
        SetupTimeBox(_endBox, Marker.End);

        root.Children.Add(new TextBlock
        {
            Text = "Raccourcis : Maj + flèche décale le début, Ctrl + flèche décale la fin, de 0,1 s (0,01 s avec Alt en plus). " +
                   "Espace : écouter. L'aperçu ne joue que dans ton casque. Le fichier d'origine n'est pas modifié.",
            Foreground = muted, FontSize = 12, Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap
        });

        var buttons = new DockPanel { LastChildFill = false };
        Button B(string text, RoutedEventHandler onClick, Dock dock, bool accent = false)
        {
            var b = new Button { Content = text, Style = flat, Margin = dock == Dock.Left ? new Thickness(0, 0, 8, 0) : new Thickness(8, 0, 0, 0) };
            if (accent) b.Background = (Brush)Application.Current.Resources["Accent"];
            b.Click += onClick;
            DockPanel.SetDock(b, dock);
            buttons.Children.Add(b);
            return b;
        }
        B("▶ Écouter", (_, _) => Preview(), Dock.Left).ToolTip = "Écouter la partie gardée (Espace)";
        B("■", (_, _) => _stopPreview(), Dock.Left).ToolTip = "Arrêter l'aperçu";
        B("Normaliser", (_, _) => Normalize(), Dock.Left).ToolTip =
            $"Règle le volume pour que le son paraisse aussi fort que les autres ({targetLufs:0} LUFS), sans saturer";
        B("Réinitialiser", (_, _) => { _volume.Value = 1; _start.Value = 0; _end.Value = _durationMs; SetView(0, _durationMs); }, Dock.Left);
        B("Enregistrer", (_, _) => { CommitBoxes(); DialogResult = true; }, Dock.Right, accent: true).IsDefault = true;
        B("Annuler", (_, _) => DialogResult = false, Dock.Right).IsCancel = true;
        root.Children.Add(buttons);

        Content = root;
        _volume.ValueChanged += (_, _) => Refresh();
        _start.ValueChanged += (_, _) => { if (!_updating && _start.Value > _end.Value - MinLengthMs) Clamp(_start, _end.Value - MinLengthMs); Refresh(); RestartMeasure(); };
        _end.ValueChanged += (_, _) => { if (!_updating && _end.Value < _start.Value + MinLengthMs) Clamp(_end, _start.Value + MinLengthMs); Refresh(); RestartMeasure(); };
        PreviewKeyDown += Window_PreviewKeyDown;
        Closed += (_, _) => { _measureTimer.Stop(); _stopPreview(); };
        if (item.MeasurementValid && item.MeasuredPeakDb is double pk)
        {
            _measured = new LoudnessInfo(item.MeasuredLufs!.Value, pk);
            _measuredKey = item.TrimKey;
        }
        else MeasureNow();
        Refresh();
    }

    private void Preview()
    {
        CommitBoxes();
        _preview(new PlaybackOptions(Volume, TrimStartMs, TrimEndMs));
    }

    /// <summary>Prend en compte une valeur tapée mais pas encore validée (bouton cliqué sans quitter le champ).</summary>
    private void CommitBoxes()
    {
        if (_startBox.IsKeyboardFocusWithin) CommitBox(_startBox, Marker.Start);
        if (_endBox.IsKeyboardFocusWithin) CommitBox(_endBox, Marker.End);
    }

    private static (TextBlock, Slider) AddSlider(Panel parent, double min, double max, double value, double step)
    {
        var label = new TextBlock { FontSize = 13 };
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, SmallChange = step,
                                  LargeChange = step * 10, Margin = new Thickness(0, 2, 0, 10) };
        parent.Children.Add(label);
        parent.Children.Add(slider);
        return (label, slider);
    }

    /// <summary>Ligne « Début : [ 1,250 ] s  (raccourci) » suivie du curseur.</summary>
    private static (TextBox, Slider) AddTrimRow(Panel parent, string title, string shortcut, double max, double value, Brush muted)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = title + " :", FontSize = 13, Width = 52, VerticalAlignment = VerticalAlignment.Center });
        var box = new TextBox { Width = 96, FontSize = 13, Style = (Style)Application.Current.Resources["SearchBox"],
                                ToolTip = "Temps en secondes (ex. 1,25 ou 0:01,25). Entrée pour valider, ↑ / ↓ pour ±0,1 s." };
        row.Children.Add(box);
        row.Children.Add(new TextBlock { Text = " s", FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = "   " + shortcut, FontSize = 12, Foreground = muted, VerticalAlignment = VerticalAlignment.Center });
        var slider = new Slider { Minimum = 0, Maximum = max, Value = value, SmallChange = 10,
                                  LargeChange = 100, Margin = new Thickness(0, 4, 0, 10) };
        parent.Children.Add(row);
        parent.Children.Add(slider);
        return (box, slider);
    }

    private void Clamp(Slider s, double v)
    {
        _updating = true;
        s.Value = Math.Clamp(v, s.Minimum, s.Maximum);
        _updating = false;
    }

    // ===== Placement du début et de la fin =====

    /// <summary>Place le début ou la fin (en ms), sans croiser l'autre repère.</summary>
    private void SetMarker(Marker m, double ms)
    {
        ms = Math.Round(ms);
        if (m == Marker.Start)
            _start.Value = Math.Clamp(ms, 0, Math.Max(0, _end.Value - MinLengthMs));
        else if (m == Marker.End)
            _end.Value = Math.Clamp(ms, Math.Min(_durationMs, _start.Value + MinLengthMs), _durationMs);
    }

    private double ValueOf(Marker m) => m == Marker.Start ? _start.Value : _end.Value;

    private void Nudge(Marker m, int deltaMs)
    {
        SetMarker(m, ValueOf(m) + deltaMs);
        EnsureVisible(ValueOf(m));
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Alt fait passer la touche dans SystemKey.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var inText = Keyboard.FocusedElement is TextBox;

        if ((key == Key.Left || key == Key.Right) && !inText)
        {
            var target = (mods & ModifierKeys.Shift) != 0 ? Marker.Start
                       : (mods & ModifierKeys.Control) != 0 ? Marker.End : Marker.None;
            if (target == Marker.None) return;
            var step = (mods & ModifierKeys.Alt) != 0 ? FineStepMs : StepMs;
            Nudge(target, key == Key.Left ? -step : step);
            e.Handled = true;
        }
        else if (key == Key.Space && !inText && mods == ModifierKeys.None)
        {
            Preview();
            e.Handled = true;
        }
    }

    // ===== Saisie au clavier dans les champs Début / Fin =====

    private void SetupTimeBox(TextBox box, Marker m)
    {
        box.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            switch (key)
            {
                case Key.Enter:
                    CommitBox(box, m);
                    box.SelectAll();
                    e.Handled = true; // sinon Entrée déclenche « Enregistrer »
                    break;
                case Key.Escape:
                    box.Text = FormatTime(ValueOf(m));
                    box.SelectAll();
                    e.Handled = true; // sinon Échap ferme la fenêtre
                    break;
                case Key.Up:
                case Key.Down:
                    CommitBox(box, m);
                    var step = (Keyboard.Modifiers & ModifierKeys.Alt) != 0 ? FineStepMs : StepMs;
                    Nudge(m, key == Key.Up ? step : -step);
                    box.Text = FormatTime(ValueOf(m));
                    box.SelectAll();
                    e.Handled = true;
                    break;
            }
        };
        box.LostKeyboardFocus += (_, _) => CommitBox(box, m);
        box.GotKeyboardFocus += (_, _) => box.SelectAll();
    }

    private void CommitBox(TextBox box, Marker m)
    {
        if (TryParseTime(box.Text, out var ms))
        {
            SetMarker(m, ms);
            EnsureVisible(ValueOf(m));
        }
        box.Text = FormatTime(ValueOf(m));
    }

    /// <summary>Accepte « 1,25 », « 1.25 », « 1,25 s » ou « 0:01,25 » (minutes:secondes).</summary>
    internal static bool TryParseTime(string text, out double ms)
    {
        ms = 0;
        var t = text.Trim().TrimEnd('s', 'S').Trim().Replace(',', '.');
        if (t.Length == 0) return false;
        double minutes = 0;
        var colon = t.LastIndexOf(':');
        if (colon >= 0)
        {
            if (!double.TryParse(t[..colon], NumberStyles.Float, CultureInfo.InvariantCulture, out minutes)) return false;
            t = t[(colon + 1)..];
        }
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)) return false;
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || double.IsNaN(minutes) || double.IsInfinity(minutes)) return false;
        ms = (minutes * 60 + seconds) * 1000;
        return true;
    }

    private static string FormatTime(double ms) => (ms / 1000).ToString("0.000", CultureInfo.CurrentCulture);

    // ===== Souris sur la forme d'onde =====

    private double XOf(double ms) => (ms - _viewStart) * WaveWidth / _viewSpan;
    private double MsOf(double x) => Math.Clamp(_viewStart + x * _viewSpan / WaveWidth, 0, _durationMs);

    /// <summary>Repère sous la souris (à quelques pixels près), le plus proche s'il y en a deux.</summary>
    private Marker MarkerNear(double x)
    {
        var ds = Math.Abs(XOf(_start.Value) - x);
        var de = Math.Abs(XOf(_end.Value) - x);
        if (Math.Min(ds, de) > GrabPx) return Marker.None;
        if (Math.Abs(ds - de) < 0.5) return x < XOf(_start.Value) ? Marker.Start : Marker.End;
        return ds < de ? Marker.Start : Marker.End;
    }

    private void BeginDrag(MouseButtonEventArgs e, Marker byButton)
    {
        _waveArea.Focus(); // retire le focus d'un champ texte : les raccourcis marchent tout de suite
        var x = e.GetPosition(_waveArea).X;
        var grabbed = MarkerNear(x);
        _drag = grabbed != Marker.None ? grabbed : byButton;
        // Repère attrapé : il suit la souris sans sauter ; sinon il vient sous le clic.
        _dragOffsetMs = grabbed != Marker.None ? ValueOf(grabbed) - MsOf(x) : 0;
        if (grabbed == Marker.None) SetMarker(_drag, MsOf(x));
        _waveArea.CaptureMouse();
        e.Handled = true;
    }

    private void EndDrag()
    {
        _drag = Marker.None;
        if (_waveArea.IsMouseCaptured) _waveArea.ReleaseMouseCapture();
    }

    private void Wave_MouseMove(object sender, MouseEventArgs e)
    {
        var x = e.GetPosition(_waveArea).X;
        if (_drag != Marker.None)
        {
            SetMarker(_drag, MsOf(x) + _dragOffsetMs);
            // Hors de la zone affichée en étant zoomé : la vue suit le repère.
            if (x < 0 || x > WaveWidth) EnsureVisible(ValueOf(_drag));
            x = Math.Clamp(XOf(ValueOf(_drag)), 0, WaveWidth);
        }
        else
            _waveArea.Cursor = MarkerNear(x) != Marker.None ? Cursors.SizeWE : Cursors.IBeam;
        ShowHover(x);
    }

    private void ShowHover(double x)
    {
        if (x < 0 || x > WaveWidth) { HideHover(); return; }
        Canvas.SetLeft(_hoverLine, Math.Round(x));
        _hoverLine.Visibility = Visibility.Visible;
        _viewLabel.Text = $"Curseur : {Seconds(MsOf(x), 3)}" + ZoomText();
    }

    private void HideHover()
    {
        _hoverLine.Visibility = Visibility.Collapsed;
        _viewLabel.Text = ViewText();
    }

    private void Wave_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (_durationMs <= 0) return;
        var x = e.GetPosition(_waveArea).X;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            SetView(_viewStart - Math.Sign(e.Delta) * _viewSpan * 0.15, _viewSpan);
            return;
        }
        // Zoom autour du point sous la souris.
        var anchor = MsOf(x);
        var span = Math.Clamp(_viewSpan * (e.Delta > 0 ? 0.75 : 1 / 0.75), Math.Min(MinViewMs, _durationMs), _durationMs);
        SetView(anchor - x / WaveWidth * span, span);
        ShowHover(x);
    }

    private void SetView(double start, double span)
    {
        _viewSpan = Math.Clamp(span, Math.Min(MinViewMs, Math.Max(1, _durationMs)), Math.Max(1, _durationMs));
        _viewStart = Math.Clamp(start, 0, Math.Max(0, _durationMs - _viewSpan));
        Refresh();
    }

    /// <summary>Fait défiler la vue zoomée pour que ce temps soit affiché.</summary>
    private void EnsureVisible(double ms)
    {
        var margin = _viewSpan * 0.05;
        if (ms < _viewStart + margin) SetView(ms - margin, _viewSpan);
        else if (ms > _viewStart + _viewSpan - margin) SetView(ms + margin - _viewSpan, _viewSpan);
    }

    private bool Zoomed => _viewSpan < _durationMs - 0.5;
    private string ZoomText() => Zoomed ? $" · zoom ×{_durationMs / _viewSpan:0.#}" : "";
    private string ViewText() => Zoomed
        ? $"Affiché : {Seconds(_viewStart, 2)} – {Seconds(_viewStart + _viewSpan, 2)}{ZoomText()}"
        : "Molette : zoomer";

    // ===== Mesure et affichage =====

    private void RestartMeasure()
    {
        _measureTimer.Stop();
        _measureTimer.Start();
    }

    private void MeasureNow()
    {
        _measured = _sound.MeasureLoudness(TrimStartMs, TrimEndMs);
        _measuredKey = TrimKey;
    }

    /// <summary>Volume perçu et pic, à 100 % puis avec le volume choisi.</summary>
    private void RefreshLevel()
    {
        if (Measured is not { } m)
        {
            _levelLabel.Text = "Mesure du volume perçu…";
            return;
        }
        if (m.IsSilent)
        {
            _levelLabel.Text = "Volume perçu : partie gardée silencieuse.";
            return;
        }
        var gainDb = LoudnessInfo.ToDb(Math.Max(Volume, 1e-6));
        var lufs = m.Lufs + gainDb;
        var peak = m.PeakDb + gainDb;
        var diff = lufs - _targetLufs;
        var verdict = Math.Abs(diff) < 1 ? "au niveau des autres sons"
                    : diff > 0 ? $"{diff:0.0} dB plus fort que la cible" : $"{-diff:0.0} dB plus faible que la cible";
        _levelLabel.Text =
            $"Volume perçu : {lufs:0.0} LUFS ({verdict}, cible {_targetLufs:0} LUFS) · mesuré à 100 % : {m.Lufs:0.0} LUFS\n" +
            $"Pic : {peak:+0.0;-0.0} dBFS" + (peak > Loudness.PeakCeilingDb ? " : sature, le limiteur l'adoucira dans Discord" : "");
        _levelLabel.Foreground = peak > 0 ? new SolidColorBrush(Color.FromRgb(0xED, 0x42, 0x45))
                                          : (Brush)Application.Current.Resources["Fg"];
    }

    private void Refresh()
    {
        RefreshLevel();
        _volumeLabel.Text = $"Volume du son : {_volume.Value:P0} ({LoudnessInfo.ToDb(Math.Max(_volume.Value, 1e-6)):+0.0;-0.0} dB)";
        if (!_startBox.IsKeyboardFocusWithin) _startBox.Text = FormatTime(_start.Value);
        if (!_endBox.IsKeyboardFocusWithin) _endBox.Text = FormatTime(_end.Value);
        _lengthLabel.Text = $"Durée gardée : {Seconds(_end.Value - _start.Value, 2)} sur {Seconds(_durationMs, 2)}";
        if (_hoverLine.Visibility != Visibility.Visible) _viewLabel.Text = ViewText();

        // Barre de défilement
        _updating = true;
        _scroll.Visibility = Zoomed ? Visibility.Visible : Visibility.Hidden;
        _scroll.Maximum = Math.Max(0, _durationMs - _viewSpan);
        _scroll.ViewportSize = _viewSpan;
        _scroll.SmallChange = _viewSpan * 0.05;
        _scroll.LargeChange = _viewSpan * 0.9;
        _scroll.Value = _viewStart;
        _updating = false;

        // Zones rognées et repères, dans les coordonnées de la vue
        var xs = XOf(_start.Value);
        var xe = XOf(_end.Value);
        _shadeLeft.Width = Math.Clamp(xs, 0, WaveWidth);
        Canvas.SetLeft(_shadeLeft, 0);
        var right = Math.Clamp(xe, 0, WaveWidth);
        Canvas.SetLeft(_shadeRight, right);
        _shadeRight.Width = WaveWidth - right;
        PlaceMarker(_startMarker, xs);
        PlaceMarker(_endMarker, xe);

        // Forme d'onde : recalculée seulement si la vue ou le volume changent
        var view = (_viewStart, _viewSpan, Volume);
        if (_drawn != view)
        {
            if (_drawn is not { } d || d.start != _viewStart || d.span != _viewSpan)
                (_min, _max) = ComputePeaks(_sound, _viewStart, _viewSpan, WaveWidth);
            _wave.Source = DrawWave(_min, _max, Volume);
            _drawn = view;
        }
    }

    private static string Seconds(double ms, int decimals) =>
        (ms / 1000).ToString(decimals == 3 ? "0.000" : "0.00", CultureInfo.CurrentCulture) + " s";

    /// <summary>Repère : trait vertical avec une languette en haut, tournée vers la partie gardée.</summary>
    private static FrameworkElement MakeMarker(Brush brush, bool tabOnRight)
    {
        var c = new Canvas { Width = 0, Height = WaveHeight, IsHitTestVisible = false };
        var line = new Rectangle { Fill = brush, Width = 2, Height = WaveHeight };
        Canvas.SetLeft(line, -1);
        var tab = new Polygon
        {
            Fill = brush,
            Points = tabOnRight
                ? new PointCollection { new(0, 0), new(9, 0), new(0, 10) }
                : new PointCollection { new(0, 0), new(-9, 0), new(0, 10) }
        };
        var tabBottom = new Polygon
        {
            Fill = brush,
            Points = tabOnRight
                ? new PointCollection { new(0, WaveHeight), new(9, WaveHeight), new(0, WaveHeight - 10) }
                : new PointCollection { new(0, WaveHeight), new(-9, WaveHeight), new(0, WaveHeight - 10) }
        };
        c.Children.Add(line);
        c.Children.Add(tab);
        c.Children.Add(tabBottom);
        return c;
    }

    private static void PlaceMarker(FrameworkElement marker, double x)
    {
        // Un repère pile au bord reste visible (sa languette déborde vers l'intérieur).
        var visible = x >= -1 && x <= WaveWidth + 1;
        marker.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetLeft(marker, Math.Clamp(x, 1, WaveWidth - 1));
    }

    /// <summary>Règle le volume pour atteindre la cible de volume perçu, sans dépasser le plafond de pic.</summary>
    private void Normalize()
    {
        if (Measured == null) MeasureNow();
        var m = Measured!.Value;
        if (m.IsSilent) return;
        var g = Loudness.GainFor(m, _targetLufs, MaxVolume, out _);
        _volume.Value = Math.Clamp(g, _volume.Minimum, _volume.Maximum);
    }

    /// <summary>Minimum et maximum des échantillons pour chaque colonne de la plage affichée.</summary>
    private static (float[] min, float[] max) ComputePeaks(CachedSound sound, double viewStartMs, double viewSpanMs, int columns)
    {
        var min = new float[columns];
        var max = new float[columns];
        var samples = sound.Samples;
        var ch = sound.Format.Channels;
        var rate = sound.Format.SampleRate;
        long frames = samples.LongLength / ch;
        if (frames == 0) return (min, max);
        long FrameAt(double ms) => Math.Clamp((long)(ms * rate / 1000), 0, frames);
        for (int c = 0; c < columns; c++)
        {
            long a = FrameAt(viewStartMs + viewSpanMs * c / columns);
            long b = FrameAt(viewStartMs + viewSpanMs * (c + 1) / columns);
            if (b <= a) b = Math.Min(frames, a + 1);
            if (a >= frames) break;
            float lo = float.MaxValue, hi = float.MinValue;
            for (long i = a * ch; i < b * ch; i++)
            {
                var v = samples[i];
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
            min[c] = lo;
            max[c] = hi;
        }
        return (min, max);
    }

    /// <summary>
    /// Dessine la forme d'onde (min / max par colonne, pour voir la vraie forme une fois zoomé) ;
    /// les parties qui saturent (au-delà de 100 %) passent en rouge.
    /// </summary>
    private static ImageSource DrawWave(float[] min, float[] max, float gain)
    {
        var ok = new StreamGeometry();
        var clip = new StreamGeometry();
        double mid = WaveHeight / 2.0, amp = mid - 2;
        using (var okCtx = ok.Open())
        using (var clipCtx = clip.Open())
        {
            for (int x = 0; x < min.Length; x++)
            {
                double hi = max[x] * gain, lo = min[x] * gain;
                var ctx = hi > 1.0 || lo < -1.0 ? clipCtx : okCtx;
                double top = mid - Math.Clamp(hi, -1, 1) * amp;
                double bottom = mid - Math.Clamp(lo, -1, 1) * amp;
                if (bottom - top < 1) { var m = (top + bottom) / 2; top = m - 0.5; bottom = m + 0.5; }
                ctx.BeginFigure(new Point(x + 0.5, top), false, false);
                ctx.LineTo(new Point(x + 0.5, bottom), true, false);
            }
        }
        var group = new DrawingGroup();
        // Rectangle transparent : fixe les dimensions du dessin.
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, min.Length, WaveHeight))));
        group.Children.Add(new GeometryDrawing(null, new Pen((Brush)Application.Current.Resources["Accent"], 1), ok));
        group.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromRgb(0xED, 0x42, 0x45)), 1), clip));
        return new DrawingImage(group);
    }
}
