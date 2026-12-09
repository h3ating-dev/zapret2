using System;
using System.Windows;
using Lazeyka.Core;

namespace Lazeyka.UI;

public partial class SettingsWindow : Window
{
    private readonly Settings _s;
    private readonly DataStore _data;
    private readonly Engine _engine;
    private readonly MainWindow _main;

    public SettingsWindow(Settings s, DataStore data, Engine engine, MainWindow main)
    {
        _s = s;
        _data = data;
        _engine = engine;
        _main = main;
        InitializeComponent();
        Theme.Attach(this);

        AutostartBox.IsChecked = Autostart.IsEnabled();
        StartEnabledBox.IsChecked = s.StartEnabled;
        UpdatesBox.IsChecked = s.CheckUpdates;
        VerboseBox.IsChecked = s.VerboseLog;
        CustomBox.IsChecked = s.UseCustomArgs;
        CustomArgsBox.Text = s.CustomArgs;
        CmdBox.Text = main.PreviewCommandLine();

        AboutTitle.Text = $"Лазейка {AppInfo.VersionText}";
        AboutText.Text =
            "Неофициальная оболочка для zapret2. Весь обход делает движок zapret2 от bol-van (лицензия MIT), " +
            "Лазейка только подбирает настройки и запускает его.\n" +
            $"Данные: сервисы v{data.Services.Version}, методы v{data.Strategies.Version} ({data.Source}), " +
            $"методов: {data.Strategies.Strategies.Count}." +
            (s.SelectedAt != null ? $"\nПоследний подбор: {s.SelectedAt:dd.MM.yyyy HH:mm}." : "");
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var wantAutostart = AutostartBox.IsChecked == true;
        if (wantAutostart != Autostart.IsEnabled())
        {
            if (!Autostart.Set(wantAutostart))
                MessageBox.Show(this, "Не получилось включить автозапуск. Подробности — в журнале.", AppInfo.Name);
        }
        _s.Autostart = wantAutostart;
        _s.StartEnabled = StartEnabledBox.IsChecked == true;
        _s.CheckUpdates = UpdatesBox.IsChecked == true;

        var engineChanged = _s.VerboseLog != (VerboseBox.IsChecked == true)
                            || _s.UseCustomArgs != (CustomBox.IsChecked == true)
                            || (CustomBox.IsChecked == true && _s.CustomArgs != CustomArgsBox.Text.Trim());
        _s.VerboseLog = VerboseBox.IsChecked == true;
        _s.UseCustomArgs = CustomBox.IsChecked == true && CustomArgsBox.Text.Trim().Length > 0;
        _s.CustomArgs = CustomArgsBox.Text.Trim();
        _s.Save();

        Close();
        if (engineChanged) await _main.RestartEngineAsync();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Report_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = Reporter.Create(_s, _data, _engine, _main.LastChecksText);
            Reporter.ShowInExplorer(file);
            MessageBox.Show(this, $"Готово! Архив лежит на рабочем столе:\n{System.IO.Path.GetFileName(file)}",
                AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Log.Error("Отчёт", ex);
            MessageBox.Show(this, "Не получилось собрать отчёт: " + ex.Message, AppInfo.Name);
        }
    }

    private void Log_Click(object sender, RoutedEventArgs e) => new LogWindow { Owner = this }.Show();

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Сбросить подобранные методы и свои настройки обхода?", AppInfo.Name,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Close();
        await _main.ResetAllAsync();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(CmdBox.Text); } catch { }
    }

    private void Repo_Click(object sender, RoutedEventArgs e) => Shell.Open(AppInfo.RepoUrl);
    private void Upstream_Click(object sender, RoutedEventArgs e) => Shell.Open(AppInfo.UpstreamUrl);
}
