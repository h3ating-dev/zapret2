using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Lazeyka.Core;

public sealed class SelectProgress
{
    public string Text { get; init; } = "";
    public double Fraction { get; init; }
    public ServiceResult? ServiceUpdate { get; init; }
}

public sealed class SelectionResult
{
    public Dictionary<string, StrategyDef> Assignments { get; } = new();
    public List<string> AlreadyWorking { get; } = new();
    public List<string> NeedVpn { get; } = new();
    public List<string> Unsolved { get; } = new();
    public Dictionary<string, ServiceResult> FinalResults { get; set; } = new();
}

/// <summary>
/// Автоподбор: проверяем, что заблокировано, затем по очереди пробуем методы из strategies.json.
/// Для каждого сервиса запоминаем первый сработавший метод — у разных сервисов они могут быть разными.
/// </summary>
public sealed class Selector
{
    private readonly DataStore _data;
    private readonly Engine _engine;
    private readonly Checker _checker;

    public Selector(DataStore data, Engine engine, Checker checker)
    {
        _data = data;
        _engine = engine;
        _checker = checker;
    }

    public async Task<SelectionResult> RunAsync(IProgress<SelectProgress> progress, CancellationToken ct)
    {
        var result = new SelectionResult();
        var services = _data.Services.Services;
        var report = new StringBuilder();
        report.AppendLine($"Автоподбор {DateTime.Now:yyyy-MM-dd HH:mm:ss}, методов: {_data.Strategies.Strategies.Count}");

        await _engine.StopAsync();
        Dns.ClearCache();

        // 1. Что заблокировано без обхода
        progress.Report(new SelectProgress { Text = "Смотрю, что сейчас заблокировано…", Fraction = 0.02 });
        var baseline = await _checker.CheckAsync(services, ct,
            r => progress.Report(new SelectProgress { ServiceUpdate = r, Fraction = 0.05, Text = "Смотрю, что сейчас заблокировано…" }));
        AppendResults(report, "Без обхода", baseline);

        var need = new List<ServiceDef>();
        foreach (var s in services)
        {
            var st = baseline[s.Id].State;
            if (st == ServiceState.Ok) result.AlreadyWorking.Add(s.Id);
            else need.Add(s); // в т.ч. NeedVpn: вдруг часть адресов всё-таки оживёт
        }
        Log.Info($"Без обхода работает: {string.Join(", ", result.AlreadyWorking)}; нужно чинить: {string.Join(", ", need.Select(s => s.Id))}");

        // 2. Перебор методов
        var strategies = _data.Strategies.Strategies;
        var unsolved = need.ToList();
        // Лучший частичный результат (сколько адресов сервиса ожило) — на случай, если полностью не починит ничто.
        var best = need.ToDictionary(s => s.Id, s => (score: OkCount(baseline[s.Id]), strat: (StrategyDef?)null));
        var startFails = 0;
        for (var i = 0; i < strategies.Count && unsolved.Count > 0; i++)
        {
            ct.ThrowIfCancellationRequested();
            var strat = strategies[i];
            var frac = 0.08 + 0.85 * i / strategies.Count;
            var solvedNames = need.Where(s => result.Assignments.ContainsKey(s.Id)).Select(s => s.Name).ToList();
            progress.Report(new SelectProgress
            {
                Text = $"Пробую метод {i + 1} из {strategies.Count}…" +
                       (solvedNames.Count > 0 ? $"  Уже работает: {string.Join(", ", solvedNames)} ✓" : ""),
                Fraction = frac,
            });

            var cfg = new EngineConfig { IncludeQuicAndExtras = false };
            foreach (var s in unsolved) cfg.Assignments[s.Id] = strat;

            if (!await _engine.StartAsync(ConfigBuilder.Build(cfg, _data), null, ct))
            {
                report.AppendLine($"[{strat.Id}] не запустился: {_engine.LastError}");
                // Несколько отказов подряд — проблема не в методе, а в движке/драйвере. Нет смысла перебирать дальше.
                if (++startFails >= 3 || !Paths.EngineLooksComplete(out _))
                {
                    SaveReport(report.ToString());
                    throw new InvalidOperationException(_engine.LastError +
                        "\n\nЧасто причина — антивирус удалил или заблокировал WinDivert64.sys из папки engine. " +
                        "Добавьте папку Лазейки в исключения антивируса и распакуйте архив заново.");
                }
                continue;
            }
            startFails = 0;

            var res = await _checker.CheckAsync(unsolved, ct);
            await _engine.StopAsync();
            AppendResults(report, $"Метод {strat.Id}", res);

            foreach (var s in unsolved.ToList())
            {
                var score = OkCount(res[s.Id]);
                if (score > best[s.Id].score) best[s.Id] = (score, strat);
                if (res[s.Id].State == ServiceState.Ok)
                {
                    result.Assignments[s.Id] = strat;
                    unsolved.Remove(s);
                    Log.Info($"{s.Name}: подходит метод «{strat.Name}» ({strat.Id})");
                    progress.Report(new SelectProgress { ServiceUpdate = res[s.Id], Fraction = frac });
                }
            }
        }

        // Не починенные полностью: берём лучший частичный метод, иначе — VPN или «не решено».
        foreach (var s in unsolved)
        {
            if (best[s.Id].strat is { } partial)
            {
                result.Assignments[s.Id] = partial; // ожил хотя бы частично — лучше, чем ничего
                Log.Info($"{s.Name}: полностью не чинится, беру частично рабочий метод «{partial.Name}»");
            }
            else if (baseline[s.Id].State == ServiceState.NeedVpn) result.NeedVpn.Add(s.Id);
            else result.Unsolved.Add(s.Id);
        }

        // 3. Финальная проверка общей конфигурации
        progress.Report(new SelectProgress { Text = "Проверяю итоговую настройку…", Fraction = 0.95 });
        if (result.Assignments.Count > 0)
        {
            var final = new EngineConfig();
            foreach (var (id, strat) in result.Assignments) final.Assignments[id] = strat;
            if (await _engine.StartAsync(ConfigBuilder.Build(final, _data), null, ct))
            {
                result.FinalResults = await _checker.CheckAsync(services, ct,
                    r => progress.Report(new SelectProgress { ServiceUpdate = r, Fraction = 0.97, Text = "Проверяю итоговую настройку…" }));
                await _engine.StopAsync();
                AppendResults(report, "Итог", result.FinalResults);
            }
        }
        else
        {
            result.FinalResults = baseline;
        }

        SaveReport(report.ToString());
        progress.Report(new SelectProgress { Text = "Готово", Fraction = 1 });
        return result;
    }

    private static int OkCount(ServiceResult r) => r.Targets.Count(t => t.Ok);

    private static void AppendResults(StringBuilder sb, string title, Dictionary<string, ServiceResult> res)
    {
        sb.AppendLine($"--- {title}");
        foreach (var r in res.Values)
        {
            sb.AppendLine($"  {r.ServiceId}: {r.State}");
            foreach (var t in r.Targets) sb.AppendLine("     " + t);
        }
    }

    public static void SaveReport(string text)
    {
        try
        {
            Paths.EnsureDirs();
            File.WriteAllText(Path.Combine(Paths.LogDir, "last-selection.txt"), text);
        }
        catch { /* не критично */ }
    }
}
