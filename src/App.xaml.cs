using System.Threading;
using System.Windows;

namespace Echobox;

public partial class App : Application
{
    private const string MutexName = "Echobox.SingleInstance";
    private const string ShowEventName = "Echobox.ShowWindow";
    private static Mutex? _singleInstance;
    private bool _ownsMutex;
    private EventWaitHandle? _showEvent;
    private Audio.ClipoStream? _clipo;
    private Audio.ClipoStream? _clipoVoice;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Une seule instance d'Echobox à la fois. Relancer l'appli (raccourci du Bureau…) ré-affiche
        // simplement la fenêtre de celle qui tourne déjà dans la zone de notification.
        var justUpdated = e.Args.Contains(Updater.UpdatedArg);
        var relocated = e.Args.Contains(Updater.RelocatedArg);
        var imported = e.Args.Contains(Echobox.MainWindow.ImportedArg);
        // Arrête l'ancienne « Soundboard » et les copies plus anciennes d'Echobox encore lancées :
        // elles garderaient les raccourcis clavier, le micro virtuel et le tube Clipo.
        LegacyCleanup.StopOldInstances();
        _singleInstance = new Mutex(false, MutexName);
        try
        {
            // Après une mise à jour ou un import, l'ancienne instance met une ou deux secondes à se fermer : on l'attend.
            _ownsMutex = _singleInstance.WaitOne(justUpdated || relocated || imported ? TimeSpan.FromSeconds(20) : TimeSpan.Zero);
        }
        catch (AbandonedMutexException) { _ownsMutex = true; }
        if (!_ownsMutex)
        {
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            Shutdown();
            return;
        }
        // Lancée depuis l'intérieur du zip (dossier temporaire) : on s'installe dans le dossier
        // standard et on se relance de là, sinon les mises à jour échouent et Windows peut
        // effacer l'appli en vidant ses fichiers temporaires.
        if (!relocated && Updater.IsRunningFromTemp() &&
            Updater.RelocateToInstallDir(startHidden: e.Args.Contains(AutoStart.MinimizedArg)))
        {
            Shutdown();
            return;
        }
        if (justUpdated || relocated) Updater.CleanupOldFiles();
        // Désinstalle l'ancienne version (dossier, raccourcis) sans toucher aux données.
        _ = Task.Run(LegacyCleanup.RemoveOldInstallAndFixShortcuts);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Echobox : erreur", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        base.OnStartup(e);

        // Le tube pour Clipo démarre avec l'application, même si la fenêtre reste cachée.
        _clipo = new Audio.ClipoStream();
        _clipoVoice = new Audio.ClipoStream(Audio.ClipoStream.VoicePipeName);
        var window = new MainWindow(_clipo, _clipoVoice);
        MainWindow = window;
        var autoStarted = e.Args.Contains(AutoStart.MinimizedArg);
        if (!(autoStarted && window.StartMinimizedSetting)) window.Show();
        if (justUpdated) window.NotifyUpdated();
        if (imported) window.NotifyImported();

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var thread = new Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(() => window.ShowFromTray());
        }) { IsBackground = true, Name = "ShowWindowListener" };
        thread.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _clipo?.Dispose();
        _clipoVoice?.Dispose();
        if (_ownsMutex) { try { _singleInstance?.ReleaseMutex(); } catch { } }
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
