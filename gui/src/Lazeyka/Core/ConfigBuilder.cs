using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Lazeyka.Core;

/// <summary>Что нужно запустить: какие сервисы каким методом обходить.</summary>
public sealed class EngineConfig
{
    /// <summary>id сервиса → метод.</summary>
    public Dictionary<string, StrategyDef> Assignments { get; } = new();
    public bool IncludeQuicAndExtras { get; set; } = true;
    public bool Verbose { get; set; }
    /// <summary>Если задано — эта строка целиком уходит в winws2 (режим «для продвинутых»).</summary>
    public string? CustomArgs { get; set; }
}

/// <summary>Собирает командную строку winws2 из выбранных методов.</summary>
public static class ConfigBuilder
{
    public static List<string> Build(EngineConfig cfg, DataStore data)
    {
        var a = new List<string>();
        var st = data.Strategies;

        // --- что перехватывать из ядра ---
        a.Add("--wf-tcp-out=443");

        var groups = cfg.Assignments
            .Select(kv => (svc: data.FindService(kv.Key), strat: kv.Value))
            .Where(x => x.svc != null)
            .GroupBy(x => x.strat.Id)
            .ToList();

        var blockedServiceIds = cfg.Assignments.Keys.ToHashSet();
        var extras = cfg.IncludeQuicAndExtras
            ? st.Extras.Where(e => e.Services.Any(blockedServiceIds.Contains)).ToList()
            : new List<ExtraDef>();
        var useQuic = cfg.IncludeQuicAndExtras && st.Quic != null && groups.Count > 0;

        var rawParts = new List<string>();
        if (useQuic) rawParts.AddRange(st.Quic!.WfRawParts);
        foreach (var e in extras) rawParts.AddRange(e.WfRawParts);
        foreach (var p in rawParts.Distinct())
        {
            var f = Path.Combine(Paths.WinDivertFilterDir, p);
            if (File.Exists(f)) a.Add("--wf-raw-part=@" + f);
            else Log.Warn($"Нет файла фильтра {f}, пропускаю");
        }

        // --- Lua и блобы ---
        a.Add("--lua-init=@" + Path.Combine(Paths.EngineLuaDir, "zapret-lib.lua"));
        a.Add("--lua-init=@" + Path.Combine(Paths.EngineLuaDir, "zapret-antidpi.lua"));
        foreach (var l in st.LuaInit)
            a.Add("--lua-init=@" + Path.Combine(data.LuaDir, l));
        foreach (var b in st.Blobs)
        {
            var f = Path.Combine(Paths.FakeDir, b.File);
            if (File.Exists(f)) a.Add($"--blob={b.Name}:@{f}");
            else Log.Warn($"Нет файла блоба {f}");
        }

        if (cfg.Verbose) a.Add("--debug");

        // --- профили ---
        var profiles = new List<List<string>>();
        var i = 0;
        foreach (var g in groups)
        {
            var hosts = g.SelectMany(x => x.svc!.Hosts).Distinct().ToList();
            var file = WriteHostlist($"group{++i}", hosts);
            var p = new List<string>
            {
                "--filter-tcp=443", "--filter-l7=tls", "--hostlist=" + file,
                "--out-range=-d10",
            };
            p.AddRange(DataStore.SplitArgs(g.First().strat.Args));
            profiles.Add(p);
        }

        if (useQuic)
        {
            var hosts = groups.SelectMany(g => g.SelectMany(x => x.svc!.Hosts)).Distinct().ToList();
            var file = WriteHostlist("quic", hosts);
            var p = new List<string>();
            p.AddRange(DataStore.SplitArgs(st.Quic!.Filter));
            p.Add("--hostlist=" + file);
            p.AddRange(DataStore.SplitArgs(st.Quic.Args));
            profiles.Add(p);
        }

        foreach (var e in extras)
        {
            var p = new List<string>();
            p.AddRange(DataStore.SplitArgs(e.Filter));
            p.AddRange(DataStore.SplitArgs(e.Args));
            profiles.Add(p);
        }

        for (var k = 0; k < profiles.Count; k++)
        {
            if (k > 0) a.Add("--new");
            a.AddRange(profiles[k]);
        }
        return a;
    }

    private static string WriteHostlist(string name, IEnumerable<string> hosts)
    {
        Paths.EnsureDirs();
        var file = Path.Combine(Paths.HostsDir, name + ".txt");
        File.WriteAllText(file, string.Join("\n", hosts) + "\n", new UTF8Encoding(false));
        return file;
    }

    /// <summary>Командная строка для показа человеку.</summary>
    public static string ToDisplay(IEnumerable<string> args)
    {
        var sb = new StringBuilder("winws2.exe");
        foreach (var x in args)
        {
            sb.Append(x.StartsWith("--new", StringComparison.Ordinal) ? " ^\n  " : " ");
            sb.Append(x.Contains(' ') ? $"\"{x}\"" : x);
        }
        return sb.ToString();
    }
}
