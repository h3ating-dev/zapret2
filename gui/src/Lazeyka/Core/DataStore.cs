using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Lazeyka.Core;

/// <summary>
/// Списки сервисов и методов обхода. Берутся из трёх мест (самое свежее побеждает):
/// 1) вшитые в exe; 2) скачанные ранее в кэш; 3) свежие с GitHub при запуске.
/// Так методы можно обновлять, не пересобирая программу.
/// </summary>
public sealed class DataStore
{
    public ServicesFile Services { get; private set; } = new();
    public StrategiesFile Strategies { get; private set; } = new();
    /// <summary>Папка, где лежат Lua-файлы из strategies.lua_init для текущего набора.</summary>
    public string LuaDir { get; private set; } = Paths.LuaDir;
    public string Source { get; private set; } = "встроенные";

    public event Action? Changed;

    private static string CacheServices => Path.Combine(Paths.CacheDir, "services.json");
    private static string CacheStrategies => Path.Combine(Paths.CacheDir, "strategies.json");
    private static string CacheLuaDir => Path.Combine(Paths.CacheDir, "lua");

    public static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"Lazeyka/{AppInfo.VersionText}");
        return h;
    }

    public void Load()
    {
        Paths.EnsureDirs();

        var embServices = Parse<ServicesFile>(ReadEmbedded("data.services.json"));
        var embStrategies = Parse<StrategiesFile>(ReadEmbedded("data.strategies.json"));
        if (embServices == null || embStrategies == null)
            throw new InvalidOperationException("Повреждены встроенные данные программы");

        // Встроенные Lua-файлы всегда кладём в LuaDir.
        foreach (var name in Assembly.GetExecutingAssembly().GetManifestResourceNames()
                     .Where(n => n.StartsWith("data.lua.", StringComparison.Ordinal)))
        {
            File.WriteAllText(Path.Combine(Paths.LuaDir, name["data.lua.".Length..]), ReadEmbedded(name));
        }

        Services = embServices;
        Strategies = embStrategies;
        LuaDir = Paths.LuaDir;
        Source = "встроенные";

        var cachedServices = TryReadCached<ServicesFile>(CacheServices, ValidateServices);
        if (cachedServices != null && cachedServices.Version > Services.Version)
        {
            Services = cachedServices;
            Source = "обновлённые";
        }

        var cachedStrategies = TryReadCached<StrategiesFile>(CacheStrategies, ValidateStrategies);
        if (cachedStrategies != null && cachedStrategies.Version > Strategies.Version
            && cachedStrategies.LuaInit.All(l => File.Exists(Path.Combine(CacheLuaDir, l))))
        {
            Strategies = cachedStrategies;
            LuaDir = CacheLuaDir;
            Source = "обновлённые";
        }

        Log.Info($"Данные: сервисы v{Services.Version}, методы v{Strategies.Version} ({Source}), методов: {Strategies.Strategies.Count}");
    }

    /// <summary>Скачивает свежие списки с GitHub (или зеркала). true — если что-то обновилось.</summary>
    public async Task<bool> UpdateFromInternetAsync(CancellationToken ct)
    {
        foreach (var mirror in AppInfo.DataMirrors)
        {
            try
            {
                var changed = await TryMirrorAsync(mirror, ct);
                if (changed)
                {
                    Load();
                    Changed?.Invoke();
                }
                return changed;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Warn($"Зеркало {mirror} недоступно: {ex.Message}");
            }
        }
        return false;
    }

    private async Task<bool> TryMirrorAsync(string mirror, CancellationToken ct)
    {
        var changed = false;

        var servicesText = await Http.GetStringAsync(mirror + "services.json", ct);
        var services = Parse<ServicesFile>(servicesText);
        var err = services == null ? "не JSON" : ValidateServices(services);
        if (err != null) throw new InvalidDataException("services.json: " + err);
        if (services!.Version > Services.Version)
        {
            WriteAtomic(CacheServices, servicesText);
            Log.Info($"Скачан новый список сервисов v{services.Version}");
            changed = true;
        }

        var strategiesText = await Http.GetStringAsync(mirror + "strategies.json", ct);
        var strategies = Parse<StrategiesFile>(strategiesText);
        err = strategies == null ? "не JSON" : ValidateStrategies(strategies);
        if (err != null) throw new InvalidDataException("strategies.json: " + err);
        if (strategies!.Version > Strategies.Version)
        {
            // Сначала все Lua-файлы, потом сам список — чтобы не остаться с битым набором.
            var tmpLua = new Dictionary<string, string>();
            foreach (var lua in strategies.LuaInit)
                tmpLua[lua] = await Http.GetStringAsync(mirror + "lua/" + lua, ct);
            Directory.CreateDirectory(CacheLuaDir);
            foreach (var (name, text) in tmpLua)
                WriteAtomic(Path.Combine(CacheLuaDir, name), text);
            WriteAtomic(CacheStrategies, strategiesText);
            Log.Info($"Скачан новый список методов v{strategies.Version} ({strategies.Strategies.Count} шт.)");
            changed = true;
        }

        return changed;
    }

    public StrategyDef? FindStrategy(string id) => Strategies.Strategies.FirstOrDefault(s => s.Id == id);
    public ServiceDef? FindService(string id) => Services.Services.FirstOrDefault(s => s.Id == id);

    // ---------- проверка содержимого (защита от мусора и подмены) ----------

    private static readonly Regex IdRx = new(@"^[a-z0-9][a-z0-9_\-]{0,40}$");
    private static readonly Regex HostRx = new(@"^(?=.{1,253}$)([a-z0-9]([a-z0-9\-]{0,61}[a-z0-9])?\.)+[a-z0-9\-]{2,63}$");
    private static readonly Regex LuaNameRx = new(@"^[A-Za-z0-9_\-.]{1,64}\.lua$");
    private static readonly Regex BinNameRx = new(@"^[A-Za-z0-9_\-.]{1,100}\.bin$");
    private static readonly Regex TxtNameRx = new(@"^[A-Za-z0-9_\-.]{1,100}\.txt$");
    private static readonly Regex BlobNameRx = new(@"^[A-Za-z_][A-Za-z0-9_]{0,40}$");
    private static readonly Regex TokenRx = new(@"^--[a-z0-9\-]+=[^\s""'`]+$");

    private static readonly string[] StrategyPrefixes = { "--payload=", "--lua-desync=", "--out-range=", "--in-range=" };
    private static readonly string[] FilterPrefixes = { "--filter-l7=", "--filter-tcp=", "--filter-udp=" };

    public static string? ValidateServices(ServicesFile f)
    {
        if (f.Services.Count == 0) return "пустой список";
        var ids = new HashSet<string>();
        foreach (var s in f.Services)
        {
            if (!IdRx.IsMatch(s.Id) || !ids.Add(s.Id)) return $"плохой id '{s.Id}'";
            if (string.IsNullOrWhiteSpace(s.Name)) return $"{s.Id}: нет имени";
            if (s.Hosts.Count == 0) return $"{s.Id}: нет доменов";
            foreach (var h in s.Hosts)
                if (!HostRx.IsMatch(h)) return $"{s.Id}: плохой домен '{h}'";
            if (s.Checks.Count == 0) return $"{s.Id}: нет проверок";
            foreach (var c in s.Checks)
            {
                if (c.Kind != "http" && c.Kind != "tls") return $"{s.Id}: плохой вид проверки '{c.Kind}'";
                if (c.Url == "youtube-video") continue;
                if (!Uri.TryCreate(c.Url, UriKind.Absolute, out var u) || u.Scheme != "https")
                    return $"{s.Id}: плохой адрес '{c.Url}'";
            }
        }
        return null;
    }

    public static string? ValidateStrategies(StrategiesFile f)
    {
        if (f.Strategies.Count == 0) return "пустой список";
        foreach (var l in f.LuaInit)
            if (!LuaNameRx.IsMatch(l)) return $"плохое имя lua '{l}'";
        foreach (var b in f.Blobs)
            if (!BlobNameRx.IsMatch(b.Name) || !BinNameRx.IsMatch(b.File)) return $"плохой блоб '{b.Name}'";
        var ids = new HashSet<string>();
        foreach (var s in f.Strategies)
        {
            if (!IdRx.IsMatch(s.Id) || !ids.Add(s.Id)) return $"плохой id метода '{s.Id}'";
            var e = ValidateTokens(s.Args, StrategyPrefixes);
            if (e != null) return $"{s.Id}: {e}";
        }
        var profiles = new List<ProfileDef>(f.Extras);
        if (f.Quic != null) profiles.Add(f.Quic);
        foreach (var p in profiles)
        {
            foreach (var w in p.WfRawParts)
                if (!TxtNameRx.IsMatch(w)) return $"плохой фильтр windivert '{w}'";
            var e = ValidateTokens(p.Filter, FilterPrefixes) ?? ValidateTokens(p.Args, StrategyPrefixes);
            if (e != null) return e;
        }
        return null;
    }

    private static string? ValidateTokens(string args, string[] allowed)
    {
        foreach (var t in SplitArgs(args))
        {
            if (!TokenRx.IsMatch(t)) return $"недопустимый параметр '{t}'";
            if (!allowed.Any(p => t.StartsWith(p, StringComparison.Ordinal))) return $"запрещённый параметр '{t}'";
            if (t.Contains('@') || t.Contains('\\') || t.Contains("..")) return $"запрещены пути в '{t}'";
        }
        return null;
    }

    public static string[] SplitArgs(string args) =>
        args.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    // ---------- вспомогательное ----------

    private static T? Parse<T>(string text) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(text, Json.Options); }
        catch { return null; }
    }

    private static T? TryReadCached<T>(string file, Func<T, string?> validate) where T : class
    {
        try
        {
            if (!File.Exists(file)) return null;
            var v = Parse<T>(File.ReadAllText(file));
            if (v == null) return null;
            var err = validate(v);
            if (err != null)
            {
                Log.Warn($"Кэш {Path.GetFileName(file)} отвергнут: {err}");
                return null;
            }
            return v;
        }
        catch (Exception ex)
        {
            Log.Warn($"Кэш {Path.GetFileName(file)} не прочитан: {ex.Message}");
            return null;
        }
    }

    private static string ReadEmbedded(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                      ?? throw new FileNotFoundException(name);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    private static void WriteAtomic(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, file, overwrite: true);
    }
}
