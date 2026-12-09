using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Lazeyka.Core;

namespace Lazeyka.UI;

public enum Mode { Off, Selecting, Starting, On, Error }

public partial class MainWindow : Window
{
    private readonly DataStore _data = new();
    private readonly Engine _engine = new();
    private readonly Checker _checker = new();
    private readonly Settings _settings;
    private readonly ObservableCollection<ServiceVM> _services = new();
    private readonly DispatcherTimer _healthTimer;
    private readonly bool _startedHidden;

    private Mode _mode = Mode.Off;
    private CancellationTokenSource? _busyCts;
    private bool _checking;
    private bool _initialized;
    private bool _exiting;
    private Updater.Release? _release;
    private string _lastChecksText = "";

    public Tray? Tray { get; set; }

    private static readonly Brush BlueBrush = Frozen(0x3B, 0x82, 0xF6);
    private static readonly Brush GreenBrush = Frozen(0x16, 0xA3, 0x4A);
    private static readonly Brush AmberBrush = Frozen(0xD9, 0x77, 0x06);
    private static readonly Brush RedBrush = Frozen(0xDC, 0x26, 0x26);

    public MainWindow(bool startedHidden)
    {
        _startedHidden = startedHidden;
        InitializeComponent();
        Theme.Attach(this);
        _settings = Settings.Load();
        ServiceList.ItemsSource = _services;

        _engine.StateChanged += () => Dispatcher.BeginInvoke(OnEngineStateChanged);
        _data.Changed += () => Dispatcher.BeginInvoke(OnDataChanged);

        _healthTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _healthTimer.Tick += async (_, _) => await HealthCheckAsync();

        Loaded += async (_, _) => await InitAsync();
        Closing += OnClosing;
    }

    // ================= запуск =================

    /// <summary>Старт без окна (автозапуск с --tray).</summary>
    public void InitializeHidden() => _ = InitAsync();

    private async Task InitAsync()
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            _data.Load();
        }
        catch (Exception ex)
        {
            Log.Error("Загрузка данных", ex);
            MessageBox.Show(ex.Message, AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        RebuildServiceList();
        SetMode(Mode.Off);

        if (!Paths.EngineLooksComplete(out var missing))
        {
            SetStatus("Не хватает файлов движка",
                "Похоже, скачан не весь архив. Скачайте полный zip из раздела Releases и распакуйте целиком.\n" +
                $"Нет файла: {missing}");
        }
        else if (_settings.WasRunning && _settings.StartEnabled && _settings.HasSelection)
        {
            await StartAsync(fromAutostart: true);
        }
        else if (_settings.HasSelection)
        {
            SetStatus("Выключено", "Нажмите «Включить» внизу.");
        }
        else
        {
            SetStatus("Привет! 👋",
                "Нажмите большую кнопку внизу. Я сам проверю, что у вас заблокировано, и подберу способ обхода. Это займёт пару минут.");
        }

        if (_settings.CheckUpdates) _ = BackgroundUpdatesAsync();
    }

    private async Task BackgroundUpdatesAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await _data.UpdateFromInternetAsync(cts.Token);
            _release = await Updater.CheckAsync(cts.Token);
            if (_release != null)
            {
                UpdateText.Text = $"Вышла новая версия Лазейки — {_release.Version.ToString(3)}.";
                UpdateBanner.Visibility = Visibility.Visible;
                Log.Info($"Доступна новая версия {_release.Version}");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Фоновое обновление: {ex.Message}");
        }
    }

    private void RebuildServiceList()
    {
        var old = _services.ToDictionary(s => s.Id);
        _services.Clear();
        foreach (var def in _data.Services.Services)
        {
            ServiceVM vm;
            try { vm = new ServiceVM(def); }
            catch { def.Color = "#888888"; vm = new ServiceVM(def); }
            if (old.TryGetValue(def.Id, out var prev) && prev.LastResult != null) vm.SetResult(prev.LastResult);
            _services.Add(vm);
        }
    }

    private void OnDataChanged()
    {
        RebuildServiceList();
        // Метод, выбранный раньше, пропал из нового списка — нужен повторный подбор.
        if (_settings.Assignments.Values.Any(id => _data.FindStrategy(id) == null))
        {
            Log.Info("В новом списке методов нет ранее выбранного — предложу подобрать заново");
            Tray?.Notify("Лазейка: обновились методы обхода",
                "Нажмите, чтобы подобрать метод заново.", () => { ShowFromTray(); _ = ReselectAsync(); });
        }
    }

    // ================= кнопки =================

    private async void Big_Click(object sender, RoutedEventArgs e)
    {
        switch (_mode)
        {
            case Mode.Off:
            case Mode.Error:
                await StartAsync(fromAutostart: false);
                break;
            case Mode.On:
                await StopAsync();
                break;
            case Mode.Selecting:
            case Mode.Starting:
                _busyCts?.Cancel();
                break;
        }
    }

    private async void Check_Click(object sender, RoutedEventArgs e) => await CheckAllAsync(manual: true);

    private async void Reselect_Click(object sender, RoutedEventArgs e) => await ReselectAsync();

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var w = new SettingsWindow(_settings, _data, _engine, this) { Owner = this };
        w.ShowDialog();
    }

    private void Help_Click(object sender, RoutedEventArgs e) => new HelpWindow { Owner = this }.ShowDialog();

    private void Update_Click(object sender, RoutedEventArgs e) =>
        Shell.Open(_release?.Url ?? AppInfo.ReleasesUrl);

    // ================= логика =================

    public async Task StartAsync(bool fromAutostart)
    {
        if (_mode is Mode.Selecting or Mode.Starting) return;

        // Мешают другие программы обхода?
        var others = Conflicts.Find();
        if (others.Count > 0)
        {
            if (fromAutostart)
            {
                SetMode(Mode.Error);
                SetStatus("Мешает другая программа", $"Запущено: {Conflicts.Describe(others)}. Закройте её и нажмите «Включить».");
                return;
            }
            var ans = MessageBox.Show(
                $"Уже запущена другая программа обхода блокировок: {Conflicts.Describe(others)}.\n\n" +
                "Две такие программы вместе не работают. Закрыть её?",
                AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes) return;
            Conflicts.KillAll(others);
        }

        // Ещё не подбирали или старый выбор устарел — подбираем.
        var needSelect = !_settings.UseCustomArgs &&
                         (!_settings.HasSelection || _settings.Assignments.Values.Any(id => _data.FindStrategy(id) == null));
        if (needSelect)
        {
            if (fromAutostart) { SetMode(Mode.Off); return; }
            if (!await SelectAsync()) return;
        }

        if (!_settings.UseCustomArgs && _settings.Assignments.Count == 0)
        {
            SetMode(Mode.Off);
            var vpn = NamesOf(_settings.Unsolved);
            SetStatus("Обход сейчас не нужен",
                vpn.Length > 0
                    ? $"Что можно — и так открывается. {vpn} — не удалось обойти, тут поможет только VPN."
                    : "Всё и так открывается. Если что-то перестанет — нажмите «Подобрать заново».");
            return;
        }

        SetMode(Mode.Starting);
        _busyCts = new CancellationTokenSource();
        bool ok;
        try
        {
            ok = _settings.UseCustomArgs
                ? await _engine.StartAsync(null, _settings.CustomArgs, _busyCts.Token)
                : await _engine.StartAsync(ConfigBuilder.Build(BuildConfig(), _data), null, _busyCts.Token);
        }
        catch (OperationCanceledException)
        {
            await _engine.StopAsync();
            SetMode(Mode.Off);
            SetStatus("Выключено", "Запуск отменён.");
            return;
        }

        if (!ok)
        {
            SetMode(Mode.Error);
            SetStatus("Не получилось включить", _engine.LastError);
            return;
        }

        _settings.WasRunning = true;
        _settings.Save();
        SetMode(Mode.On);
        _healthTimer.Start();
        await CheckAllAsync(manual: false);
    }

    public async Task StopAsync()
    {
        _healthTimer.Stop();
        await _engine.StopAsync();
        _settings.WasRunning = false;
        _settings.Save();
        SetMode(Mode.Off);
        SetStatus("Выключено", "Обход остановлен. Нажмите «Включить», чтобы снова запустить.");
        foreach (var s in _services) s.SetIdle("выключено");
    }

    private EngineConfig BuildConfig()
    {
        var cfg = new EngineConfig { Verbose = _settings.VerboseLog };
        foreach (var (svc, sid) in _settings.Assignments)
        {
            var st = _data.FindStrategy(sid);
            if (st != null && _data.FindService(svc) != null) cfg.Assignments[svc] = st;
        }
        return cfg;
    }

    /// <summary>Автоподбор. true — если выбор сделан (даже если обход ничему не нужен).</summary>
    private async Task<bool> SelectAsync()
    {
        SetMode(Mode.Selecting);
        _busyCts = new CancellationTokenSource();
        Progress.Value = 0;
        Progress.Visibility = Visibility.Visible;
        foreach (var s in _services) s.SetChecking();

        var progress = new Progress<SelectProgress>(p =>
        {
            if (!string.IsNullOrEmpty(p.Text)) SetStatus("Подбираю способ обхода…", p.Text);
            if (p.Fraction > 0) Progress.Value = p.Fraction;
            if (p.ServiceUpdate != null) Find(p.ServiceUpdate.ServiceId)?.SetResult(p.ServiceUpdate);
        });

        try
        {
            var r = await new Selector(_data, _engine, _checker).RunAsync(progress, _busyCts.Token);
            _settings.Assignments = r.Assignments.ToDictionary(kv => kv.Key, kv => kv.Value.Id);
            _settings.Unsolved = r.NeedVpn.Concat(r.Unsolved).ToList();
            _settings.SelectedAt = DateTime.Now;
            _settings.SelectedWithStrategiesVersion = _data.Strategies.Version;
            _settings.Save();
            foreach (var res in r.FinalResults.Values) Find(res.ServiceId)?.SetResult(res);
            Log.Info($"Подбор завершён. Методы: {string.Join(", ", _settings.Assignments.Select(kv => kv.Key + "=" + kv.Value))}; не решено: {string.Join(", ", _settings.Unsolved)}");
            return true;
        }
        catch (OperationCanceledException)
        {
            await _engine.StopAsync();
            SetMode(Mode.Off);
            SetStatus("Подбор отменён", "Нажмите «Включить», когда будете готовы.");
            foreach (var s in _services.Where(s => s.IsChecking)) s.SetIdle("ещё не проверялся");
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("Подбор", ex);
            await _engine.StopAsync();
            SetMode(Mode.Error);
            SetStatus("Не получилось подобрать", ex.Message);
            foreach (var s in _services.Where(s => s.IsChecking)) s.SetIdle("—");
            return false;
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
        }
    }

    public async Task ReselectAsync()
    {
        if (_mode is Mode.Selecting or Mode.Starting || _checking) return;
        var wasCustom = _settings.UseCustomArgs;
        _healthTimer.Stop();
        await _engine.StopAsync();
        _settings.UseCustomArgs = false;
        if (wasCustom) _settings.Save();
        if (await SelectAsync()) await StartAsync(fromAutostart: false);
    }

    private async Task CheckAllAsync(bool manual)
    {
        if (_checking || _mode is Mode.Selecting or Mode.Starting) return;
        _checking = true;
        UpdateButtons();
        var on = _mode == Mode.On;
        if (manual) SetStatus(on ? StatusTitle.Text : "Проверяю…", "Проверяю сервисы…");
        foreach (var s in _services) s.SetChecking();
        try
        {
            Dns.ClearCache();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var res = await _checker.CheckAsync(_data.Services.Services, cts.Token,
                r => Dispatcher.BeginInvoke(() => Find(r.ServiceId)?.SetResult(r)));
            foreach (var r in res.Values) Find(r.ServiceId)?.SetResult(r);
            SaveChecks(res);
            ShowSummary(on);
        }
        catch (Exception ex)
        {
            Log.Error("Проверка", ex);
            SetStatus("Проверка не удалась", ex.Message);
        }
        finally
        {
            _checking = false;
            UpdateButtons();
        }
    }

    private void ShowSummary(bool on)
    {
        var okCount = _services.Count(s => s.State is ServiceState.Ok or ServiceState.Slow);
        var total = _services.Count;
        var bad = _services.Where(s => s.State is ServiceState.Fail or ServiceState.NeedVpn).ToList();
        var vpn = bad.Where(s => s.State == ServiceState.NeedVpn).Select(s => s.Name).ToList();
        var fail = bad.Where(s => s.State == ServiceState.Fail).Select(s => s.Name).ToList();

        string title = on
            ? (bad.Count == 0 ? $"Всё работает: {okCount} из {total}" : $"Работает {okCount} из {total}")
            : $"Без обхода открывается {okCount} из {total}";

        var sub = new StringBuilder();
        if (!on && bad.Count > 0) sub.Append("Нажмите «Включить», чтобы это исправить. ");
        if (on && fail.Count > 0) sub.Append($"{string.Join(", ", fail)} — не открывается. Попробуйте «Подобрать заново». ");
        if (vpn.Count > 0) sub.Append($"{string.Join(", ", vpn)} — заблокирован по IP, тут поможет только VPN.");
        if (sub.Length == 0) sub.Append(on ? "Можно закрыть окно — Лазейка продолжит работать в трее." : "Обход сейчас не нужен.");
        SetStatus(title, sub.ToString().Trim());

        if (on) Tray?.SetLook(fail.Count > 0 ? TrayLook.Problem : TrayLook.On, $"Лазейка — {title}");
    }

    /// <summary>Тихая проверка раз в 30 минут: если что-то сломалось — уведомление.</summary>
    private async Task HealthCheckAsync()
    {
        if (_mode != Mode.On || _checking) return;
        var before = _services.Where(s => s.State is ServiceState.Ok or ServiceState.Slow).Select(s => s.Id).ToHashSet();
        await CheckAllAsync(manual: false);
        var broken = _services.Where(s => before.Contains(s.Id) && s.State is ServiceState.Fail or ServiceState.NeedVpn).ToList();
        if (broken.Count > 0)
        {
            var names = string.Join(", ", broken.Select(s => s.Name));
            Log.Warn($"Перестало работать: {names}");
            Tray?.Notify($"{names} перестал открываться",
                "Похоже, провайдер что-то поменял. Нажмите, чтобы подобрать метод заново.",
                () => { ShowFromTray(); _ = ReselectAsync(); });
        }
    }

    private void OnEngineStateChanged()
    {
        // Сторож не смог поднять движок после падений
        if (_engine.State == EngineState.Error && _mode == Mode.On)
        {
            _healthTimer.Stop();
            SetMode(Mode.Error);
            SetStatus("Движок остановился", _engine.LastError);
            Tray?.Notify("Лазейка остановилась", "Нажмите, чтобы открыть.", ShowFromTray);
        }
    }

    // ================= отображение =================

    private void SetMode(Mode m)
    {
        _mode = m;
        BigSub.Visibility = Visibility.Visible;
        switch (m)
        {
            case Mode.Off:
                BigButton.Background = BlueBrush;
                BigTitle.Text = "ВКЛЮЧИТЬ";
                BigSub.Visibility = Visibility.Collapsed;
                Tray?.SetLook(TrayLook.Off, "Лазейка — выключено");
                break;
            case Mode.Selecting:
                BigButton.Background = AmberBrush;
                BigTitle.Text = "ПОДБИРАЮ…";
                BigSub.Text = "нажмите, чтобы отменить";
                Tray?.SetLook(TrayLook.Busy, "Лазейка — подбираю метод");
                break;
            case Mode.Starting:
                BigButton.Background = AmberBrush;
                BigTitle.Text = "ЗАПУСКАЮ…";
                BigSub.Text = "секунду";
                Tray?.SetLook(TrayLook.Busy, "Лазейка — запускаю");
                break;
            case Mode.On:
                BigButton.Background = GreenBrush;
                BigTitle.Text = "РАБОТАЕТ";
                BigSub.Text = "нажмите, чтобы выключить";
                Tray?.SetLook(TrayLook.On, "Лазейка — работает");
                break;
            case Mode.Error:
                BigButton.Background = RedBrush;
                BigTitle.Text = "ПОПРОБОВАТЬ СНОВА";
                BigSub.Text = "что-то пошло не так — подробности выше";
                Tray?.SetLook(TrayLook.Problem, "Лазейка — ошибка");
                break;
        }
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var busy = _mode is Mode.Selecting or Mode.Starting;
        CheckButton.IsEnabled = !busy && !_checking;
        ReselectButton.IsEnabled = !busy && !_checking;
    }

    private void SetStatus(string title, string sub)
    {
        StatusTitle.Text = title;
        StatusSub.Text = sub;
    }

    private ServiceVM? Find(string id) => _services.FirstOrDefault(s => s.Id == id);

    private string NamesOf(IEnumerable<string> ids) =>
        string.Join(", ", ids.Select(id => _data.FindService(id)?.Name ?? id));

    private void SaveChecks(Dictionary<string, ServiceResult> res)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Проверка {DateTime.Now:yyyy-MM-dd HH:mm:ss}, движок: {_engine.State}");
        foreach (var r in res.Values)
        {
            sb.AppendLine($"{r.ServiceId}: {r.State}");
            foreach (var t in r.Targets) sb.AppendLine("   " + t);
        }
        _lastChecksText = sb.ToString();
        try { System.IO.File.WriteAllText(Paths.LastResultsFile, _lastChecksText); } catch { }
    }

    public string LastChecksText => _lastChecksText;

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    // ================= окно и трей =================

    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public async void ToggleFromTray()
    {
        if (_mode == Mode.On) await StopAsync();
        else if (_mode is Mode.Off or Mode.Error)
        {
            ShowFromTray();
            await StartAsync(fromAutostart: false);
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        // Пока обход работает — прячемся в трей, а не выходим.
        if (_mode is Mode.On or Mode.Selecting or Mode.Starting)
        {
            e.Cancel = true;
            Hide();
            if (!_settings.TrayHintShown)
            {
                Tray?.Notify("Лазейка работает в фоне", "Значок — рядом с часами. Выйти можно через правый клик по нему.");
                _settings.TrayHintShown = true;
                _settings.Save();
            }
            return;
        }
        e.Cancel = true;
        ExitApp();
    }

    public async void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        _busyCts?.Cancel();
        _healthTimer.Stop();
        _settings.WasRunning = _mode == Mode.On;
        _settings.Save();
        await _engine.StopAsync();
        Log.Info("Выход");
        Application.Current.Shutdown();
    }

    // Для окна настроек
    public Mode CurrentMode => _mode;
    public Task RestartEngineAsync() => _mode == Mode.On ? RestartAsync() : Task.CompletedTask;

    private async Task RestartAsync()
    {
        await _engine.StopAsync();
        SetMode(Mode.Off);
        await StartAsync(fromAutostart: false);
    }

    public async Task ResetAllAsync()
    {
        await StopAsync();
        _settings.Assignments.Clear();
        _settings.Unsolved.Clear();
        _settings.SelectedAt = null;
        _settings.UseCustomArgs = false;
        _settings.CustomArgs = "";
        _settings.Save();
        foreach (var s in _services) s.SetIdle("ещё не проверялся");
        SetStatus("Всё сброшено", "Нажмите «Включить» — подберу метод заново.");
    }

    public string PreviewCommandLine()
    {
        if (_settings.UseCustomArgs) return "winws2.exe " + _settings.CustomArgs;
        if (_engine.IsRunning) return _engine.LastCommandLine;
        if (!_settings.HasSelection) return "(ещё не подобрано)";
        return ConfigBuilder.ToDisplay(ConfigBuilder.Build(BuildConfig(), _data));
    }
}
