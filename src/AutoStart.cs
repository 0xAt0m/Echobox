using Microsoft.Win32;

namespace Echobox;

/// <summary>
/// Lancement automatique à l'ouverture de session Windows (clé « Run » de l'utilisateur,
/// sans droits administrateur). L'appli démarre alors réduite dans la zone de notification.
/// </summary>
public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Echobox";
    private const string LegacyValueName = "SoundboardW11"; // ancienne entrée avant le renommage
    public const string MinimizedArg = "--minimized";

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.DeleteValue(LegacyValueName, false);
            var exe = Environment.ProcessPath;
            if (enabled && exe != null)
                key.SetValue(ValueName, $"\"{exe}\" {MinimizedArg}");
            else
                key.DeleteValue(ValueName, false);
        }
        catch
        {
            // Accès refusé au registre : l'option restera simplement inactive.
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        catch { return false; }
    }
}
