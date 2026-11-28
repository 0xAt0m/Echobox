using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Echobox.Audio;

namespace Echobox;

/// <summary>
/// Édition non destructive d'un son : volume propre au son et rognage début / fin.
/// Le fichier importé n'est jamais modifié ; seuls les réglages sont enregistrés.
/// </summary>
public sealed class SoundEditWindow : Window
{
    private const int WaveWidth = 560;
    private const int WaveHeight = 110;
    private const int MinLengthMs = 50;

    private readonly CachedSound _sound;
    private readonly Action<PlaybackOptions> _preview;
    private readonly Action _stopPreview;
    private readonly int _durationMs;
    private readonly float[] _peaks;

    private readonly Slider _volume, _start, _end;
    private readonly TextBlock _volumeLabel, _startLabel, _endLabel, _lengthLabel;
    private readonly Image _wave;
    private readonly Rectangle _shadeLeft, _shadeRight;
    private bool _updating;

    public float Volume => (float)_volume.Value;
    public int TrimStartMs => (int)_start.Value;
    /// <summary>null si la fin n'est pas rognée.</summary>
    public int? TrimEndMs => (int)_end.Value >= _durationMs ? null : (int)_end.Value;

    public SoundEditWindow(SoundItem item, CachedSound sound, Action<PlaybackOptions> preview, Action stopPreview)
    {
        _sound = sound;
        _preview = preview;
        _stopPreview = stopPreview;
        var frames = sound.Samples.LongLength / sound.Format.Channels;
        _durationMs = (int)(frames * 1000 / sound.Format.SampleRate);
        _peaks = ComputePeaks(sound, WaveWidth);

        Title = $"Modifier « {item.Name} »";
        Width = 620; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Icon = AppIcon.Image;
        Background = (Brush)Application.Current.Resources["Bg"];
        Foreground = (Brush)Application.Current.Resources["Fg"];
        var muted = (Brush)Application.Current.Resources["Muted"];
        var flat = (Style)Application.Current.Resources["FlatButton"];

        var root = new StackPanel { Margin = new Thickness(20) };

        // Forme d'onde + zones rognées assombries
        _wave = new Image { Width = WaveWidth, Height = WaveHeight, Stretch = Stretch.Fill };
        _shadeLeft = new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), HorizontalAlignment = HorizontalAlignment.Left };
        _shadeRight = new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), HorizontalAlignment = HorizontalAlignment.Right };
        var waveGrid = new Grid { Width = WaveWidth, Height = WaveHeight, HorizontalAlignment = HorizontalAlignment.Left,
                                  Background = (Brush)Application.Current.Resources["Panel"] };
        waveGrid.Children.Add(_wave);
        waveGrid.Children.Add(_shadeLeft);
        waveGrid.Children.Add(_shadeRight);
        root.Children.Add(waveGrid);
        _lengthLabel = new TextBlock { Foreground = muted, Margin = new Thickness(0, 4, 0, 12) };
        root.Children.Add(_lengthLabel);

        (_volumeLabel, _volume) = AddSlider(root, 0, 3, item.Volume, 0.05);
        (_startLabel, _start) = AddSlider(root, 0, _durationMs, Math.Min(item.TrimStartMs, _durationMs), 10);
        (_endLabel, _end) = AddSlider(root, 0, _durationMs, item.TrimEndMs is int e ? Math.Min(e, _durationMs) : _durationMs, 10);

        root.Children.Add(new TextBlock
        {
            Text = "L'aperçu ne joue que dans ton casque. Le fichier d'origine n'est pas modifié.",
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
        B("▶ Écouter", (_, _) => _preview(new PlaybackOptions(Volume, TrimStartMs, TrimEndMs)), Dock.Left);
        B("■", (_, _) => _stopPreview(), Dock.Left).ToolTip = "Arrêter l'aperçu";
        B("Normaliser", (_, _) => Normalize(), Dock.Left).ToolTip = "Règle le volume pour que le pic de la partie gardée atteigne 100 %";
        B("Réinitialiser", (_, _) => { _volume.Value = 1; _start.Value = 0; _end.Value = _durationMs; }, Dock.Left);
        B("Enregistrer", (_, _) => DialogResult = true, Dock.Right, accent: true).IsDefault = true;
        B("Annuler", (_, _) => DialogResult = false, Dock.Right).IsCancel = true;
        root.Children.Add(buttons);

        Content = root;
        _volume.ValueChanged += (_, _) => Refresh();
        _start.ValueChanged += (_, _) => { if (!_updating && _start.Value > _end.Value - MinLengthMs) Clamp(_start, _end.Value - MinLengthMs); Refresh(); };
        _end.ValueChanged += (_, _) => { if (!_updating && _end.Value < _start.Value + MinLengthMs) Clamp(_end, _start.Value + MinLengthMs); Refresh(); };
        Closed += (_, _) => _stopPreview();
        Refresh();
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

    private void Clamp(Slider s, double v)
    {
        _updating = true;
        s.Value = Math.Clamp(v, s.Minimum, s.Maximum);
        _updating = false;
    }

    private void Refresh()
    {
        _volumeLabel.Text = $"Volume du son : {_volume.Value:P0}";
        _startLabel.Text = $"Début : {Seconds(_start.Value)}";
        _endLabel.Text = $"Fin : {Seconds(_end.Value)}";
        _lengthLabel.Text = $"Durée gardée : {Seconds(_end.Value - _start.Value)} sur {Seconds(_durationMs)}";
        if (_durationMs > 0)
        {
            _shadeLeft.Width = WaveWidth * _start.Value / _durationMs;
            _shadeRight.Width = WaveWidth * (_durationMs - _end.Value) / _durationMs;
        }
        _wave.Source = DrawWave(_peaks, Volume);
    }

    private static string Seconds(double ms) => $"{ms / 1000:0.00} s";

    private void Normalize()
    {
        var ch = _sound.Format.Channels;
        long from = (long)TrimStartMs * _sound.Format.SampleRate / 1000 * ch;
        long to = (long)(TrimEndMs ?? _durationMs) * _sound.Format.SampleRate / 1000 * ch;
        to = Math.Min(to, _sound.Samples.LongLength);
        float peak = 0;
        for (long i = from; i < to; i++) peak = Math.Max(peak, Math.Abs(_sound.Samples[i]));
        if (peak > 0.0001f) _volume.Value = Math.Min(_volume.Maximum, 0.98 / peak);
    }

    private static float[] ComputePeaks(CachedSound sound, int columns)
    {
        var peaks = new float[columns];
        var samples = sound.Samples;
        if (samples.Length == 0) return peaks;
        for (int c = 0; c < columns; c++)
        {
            long a = samples.LongLength * c / columns, b = samples.LongLength * (c + 1) / columns;
            float p = 0;
            for (long i = a; i < b; i++) p = Math.Max(p, Math.Abs(samples[i]));
            peaks[c] = p;
        }
        return peaks;
    }

    /// <summary>Dessine la forme d'onde ; les pics qui saturent (au-delà de 100 %) passent en rouge.</summary>
    private static ImageSource DrawWave(float[] peaks, float gain)
    {
        var ok = new StreamGeometry();
        var clip = new StreamGeometry();
        double mid = WaveHeight / 2.0;
        using (var okCtx = ok.Open())
        using (var clipCtx = clip.Open())
        {
            for (int x = 0; x < peaks.Length; x++)
            {
                var v = peaks[x] * gain;
                var h = Math.Min(1.0, v) * (mid - 2);
                var ctx = v > 1.0 ? clipCtx : okCtx;
                ctx.BeginFigure(new Point(x + 0.5, mid - h - 0.5), false, false);
                ctx.LineTo(new Point(x + 0.5, mid + h + 0.5), true, false);
            }
        }
        var group = new DrawingGroup();
        // Rectangle transparent : fixe les dimensions du dessin.
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, peaks.Length, WaveHeight))));
        group.Children.Add(new GeometryDrawing(null, new Pen((Brush)Application.Current.Resources["Accent"], 1), ok));
        group.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromRgb(0xED, 0x42, 0x45)), 1), clip));
        return new DrawingImage(group);
    }
}
