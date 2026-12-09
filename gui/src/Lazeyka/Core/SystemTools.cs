using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Lazeyka.Core;

/// <summary>
/// Автозапуск через планировщик заданий: с правами администратора и без окна UAC при входе.
/// Задача описывается XML, чтобы снять стандартные ограничения планировщика
/// (остановка через 3 дня работы, «не запускать от батареи»).
/// </summary>
public static class Autostart
{
    private const string TaskName = "Lazeyka";

    public static bool Set(bool enable)
    {
        if (!enable)
        {
            var (c, o) = Run("schtasks.exe", new[] { "/Delete", "/TN", TaskName, "/F" });
            Log.Info(c == 0 ? "Автозапуск выключен" : $"Автозапуск: {o}");
            return true;
        }

        var exe = Environment.ProcessPath ?? Path.Combine(Paths.AppDir, "Lazeyka.exe");
        var user = $"{Environment.UserDomainName}\\{Environment.UserName}";
        string X(string v) => System.Security.SecurityElement.Escape(v) ?? "";
        var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>Лазейка — запуск при входе в Windows</Description></RegistrationInfo>
  <Triggers>
    <LogonTrigger><Enabled>true</Enabled><UserId>{X(user)}</UserId><Delay>PT5S</Delay></LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author""><UserId>{X(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec><Command>""{X(exe)}""</Command><Arguments>--tray</Arguments><WorkingDirectory>{X(Paths.AppDir)}</WorkingDirectory></Exec>
  </Actions>
</Task>";
        var tmp = Path.Combine(Path.GetTempPath(), "lazeyka-task.xml");
        try
        {
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            var (code, output) = Run("schtasks.exe", new[] { "/Create", "/TN", TaskName, "/XML", tmp, "/F" });
            if (code != 0) Log.Error($"Автозапуск не включился: {output}");
            else Log.Info("Автозапуск включён");
            return code == 0;
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    public static bool IsEnabled() => Run("schtasks.exe", new[] { "/Query", "/TN", TaskName }).code == 0;

    private static (int code, string output) Run(string file, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(10000);
            return (p.ExitCode, o.Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}

/// <summary>Другие программы обхода, которые мешают (две копии WinDivert-перехвата не уживаются).</summary>
public static class Conflicts
{
    private static readonly string[] Names = { "winws", "winws2", "goodbyedpi", "zapret", "nfqws", "dvtws" };

    public static List<Process> Find()
    {
        var ours = Path.GetFullPath(Paths.Winws2Exe);
        var list = new List<Process>();
        foreach (var n in Names)
        {
            foreach (var p in Process.GetProcessesByName(n))
            {
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { /* нет доступа */ }
                if (path != null && string.Equals(Path.GetFullPath(path), ours, StringComparison.OrdinalIgnoreCase))
                {
                    // Наш собственный осиротевший winws2 (например, после аварии) — просто убираем.
                    try { p.Kill(true); Log.Info("Убран оставшийся от прошлого запуска winws2"); } catch { }
                    continue;
                }
                list.Add(p);
            }
        }
        return list;
    }

    public static string Describe(IEnumerable<Process> ps) =>
        string.Join(", ", ps.Select(p => p.ProcessName + ".exe").Distinct());

    public static void KillAll(IEnumerable<Process> ps)
    {
        foreach (var p in ps)
        {
            try { p.Kill(true); p.WaitForExit(3000); Log.Info($"Закрыт {p.ProcessName}"); }
            catch (Exception ex) { Log.Warn($"Не удалось закрыть {p.ProcessName}: {ex.Message}"); }
        }
    }
}

/// <summary>Кнопка «Отчёт для помощи»: собирает всё нужное для разбора проблемы в один zip.</summary>
public static class Reporter
{
    public static string Create(Settings settings, DataStore data, Engine engine, string lastChecks)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var zipPath = Path.Combine(desktop, $"Лазейка-отчёт-{DateTime.Now:yyyy-MM-dd_HH-mm}.zip");
        if (File.Exists(zipPath)) File.Delete(zipPath);

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        var info = new StringBuilder();
        info.AppendLine($"Лазейка {AppInfo.VersionText}");
        info.AppendLine($"Windows: {Environment.OSVersion} ({RuntimeInformation.OSDescription}), {RuntimeInformation.OSArchitecture}");
        info.AppendLine($"Данные: сервисы v{data.Services.Version}, методы v{data.Strategies.Version} ({data.Source})");
        info.AppendLine($"Движок: {engine.State}  {engine.LastError}");
        info.AppendLine($"Папка программы: {Paths.AppDir}");
        info.AppendLine($"Движок на месте: {Paths.EngineLooksComplete(out var miss)} {miss}");
        info.AppendLine();
        info.AppendLine("Назначенные методы:");
        foreach (var (k, v) in settings.Assignments) info.AppendLine($"  {k} → {v}");
        info.AppendLine($"Не решено: {string.Join(", ", settings.Unsolved)}");
        info.AppendLine();
        info.AppendLine("Командная строка:");
        info.AppendLine(engine.LastCommandLine);
        info.AppendLine();
        info.AppendLine("Последняя проверка:");
        info.AppendLine(lastChecks);
        AddText(zip, "сводка.txt", info.ToString());

        AddText(zip, "settings.json", JsonSerializer.Serialize(settings, Json.Options));
        foreach (var f in new[]
                 {
                     Paths.LogFile, Paths.LogFile + ".old", Paths.EngineLogFile,
                     Path.Combine(Paths.LogDir, "last-selection.txt"),
                 })
        {
            if (File.Exists(f))
            {
                using var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var entry = zip.CreateEntry(Path.GetFileName(f));
                using var dst = entry.Open();
                src.CopyTo(dst);
            }
        }
        foreach (var f in Directory.Exists(Paths.HostsDir) ? Directory.GetFiles(Paths.HostsDir) : Array.Empty<string>())
            zip.CreateEntryFromFile(f, "hosts/" + Path.GetFileName(f));

        Log.Info($"Отчёт сохранён: {zipPath}");
        return zipPath;
    }

    private static void AddText(ZipArchive zip, string name, string text)
    {
        var e = zip.CreateEntry(name);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(true));
        w.Write(text);
    }

    public static void ShowInExplorer(string file)
    {
        try { Process.Start("explorer.exe", $"/select,\"{file}\""); } catch { }
    }
}

/// <summary>Проверка новой версии программы в Releases форка.</summary>
public static class Updater
{
    public sealed record Release(Version Version, string Url, string Notes);

    public static async Task<Release?> CheckAsync(CancellationToken ct)
    {
        try
        {
            using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get,
                $"https://api.github.com/repos/{AppInfo.Repo}/releases/latest");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await DataStore.Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            var url = doc.RootElement.GetProperty("html_url").GetString() ?? AppInfo.ReleasesUrl;
            var notes = doc.RootElement.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            var vtext = tag.StartsWith("lazeyka-v", StringComparison.OrdinalIgnoreCase) ? tag[9..] : tag.TrimStart('v', 'V');
            if (!Version.TryParse(vtext, out var v)) return null;
            var cur = AppInfo.Version;
            var curShort = new Version(cur.Major, cur.Minor, Math.Max(cur.Build, 0));
            var vShort = new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
            return vShort > curShort ? new Release(vShort, url, notes) : null;
        }
        catch (Exception ex)
        {
            Log.Warn($"Проверка обновлений не удалась: {ex.Message}");
            return null;
        }
    }
}

public static class Shell
{
    public static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn($"Не открылось {url}: {ex.Message}"); }
    }
}
