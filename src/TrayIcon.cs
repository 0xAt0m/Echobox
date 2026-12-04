using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Echobox;

/// <summary>Icône de la zone de notification (à côté de l'horloge).</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;

    public TrayIcon(Action open, Action stopAll, Action quit)
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Ouvrir Echobox", null, (_, _) => open());
        menu.Items.Add("Tout arrêter", null, (_, _) => stopAll());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Quitter", null, (_, _) => quit());

        _icon = new WinForms.NotifyIcon
        {
            Text = "Echobox",
            Icon = LoadIcon(),
            ContextMenuStrip = menu,
            Visible = true
        };
        _icon.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) open(); };
    }

    private string _status = "";
    private string? _effect;

    public void SetStatus(string text)
    {
        _status = text;
        UpdateText();
    }

    /// <summary>Effet de voix actif, affiché dans l'infobulle (null = voix normale).</summary>
    public void SetEffect(string? name)
    {
        _effect = name;
        UpdateText();
    }

    private void UpdateText()
    {
        // Infobulle limitée à 63 caractères par Windows.
        var t = "Echobox – " + _status + (_effect != null ? $" · effet {_effect}" : "");
        _icon.Text = t.Length > 63 ? t[..63] : t;
    }

    public void Notify(string title, string text)
    {
        _icon.ShowBalloonTip(4000, title, text, WinForms.ToolTipIcon.Info);
    }

    private static Drawing.Icon LoadIcon()
    {
        try
        {
            using var stream = AppIcon.OpenStream();
            if (stream != null) return new Drawing.Icon(stream, WinForms.SystemInformation.SmallIconSize);
        }
        catch { }
        try
        {
            var exe = Environment.ProcessPath;
            if (exe != null)
            {
                var icon = Drawing.Icon.ExtractAssociatedIcon(exe);
                if (icon != null) return icon;
            }
        }
        catch { }
        return Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
