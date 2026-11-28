using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Echobox;

/// <summary>Le logo de l'application, intégré à l'exe (app.ico).</summary>
public static class AppIcon
{
    public static readonly Uri Uri = new("pack://application:,,,/app.ico");

    private static ImageSource? _image;

    /// <summary>Pour la propriété Icon des fenêtres (barre des tâches, Alt+Tab).</summary>
    public static ImageSource? Image
    {
        get
        {
            if (_image != null) return _image;
            try
            {
                var frame = BitmapFrame.Create(Uri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                frame.Freeze();
                _image = frame;
            }
            catch { }
            return _image;
        }
    }

    /// <summary>Flux du fichier .ico, pour l'icône de la zone de notification.</summary>
    public static Stream? OpenStream()
    {
        try { return Application.GetResourceStream(Uri)?.Stream; }
        catch { return null; }
    }
}
