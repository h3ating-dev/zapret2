using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Lazeyka.Core;
using Lazeyka.UI;

namespace Lazeyka;

public partial class App : Application
{
    private Mutex? _single;
    private EventWaitHandle? _showSignal;
    private MainWindow? _main;
    private Tray? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Только одна копия программы. Вторая просто показывает окно первой.
        _single = new Mutex(true, "Lazeyka.SingleInstance", out var first);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Lazeyka.Show");
        if (!first)
        {
            _showSignal.Set();
            Shutdown();
            return;
        }

        Paths.EnsureDirs();
        Log.Info($"===== Лазейка {AppInfo.VersionText} запущена =====");

        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error("Необработанная ошибка", ex.Exception);
            MessageBox.Show("Что-то пошло не так:\n\n" + ex.Exception.Message +
                            "\n\nЕсли повторяется — нажмите ⚙ → «Отчёт для помощи».",
                AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            ex.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            Log.Error("Фоновая ошибка", ex.Exception);
            ex.SetObserved();
        };

        Theme.Init();

        var startHidden = e.Args.Contains("--tray");
        _main = new MainWindow(startHidden);
        _tray = new Tray(_main);
        _main.Tray = _tray;

        // Сигнал от второй копии → показать окно
        var t = new Thread(() =>
        {
            while (_showSignal.WaitOne())
                Dispatcher.Invoke(() => _main.ShowFromTray());
        }) { IsBackground = true };
        t.Start();

        if (!startHidden) _main.Show();
        else _main.InitializeHidden();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        try { _single?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }
}
