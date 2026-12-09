using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Lazeyka.Core;

/// <summary>
/// Узнаём IP сайтов через зашифрованный DNS (DoH), чтобы провайдер не подсунул заглушку.
/// Если DoH недоступен — обычный системный DNS.
/// </summary>
public static class Dns
{
    private static readonly ConcurrentDictionary<string, (DateTime at, IPAddress[] ips)> Cache = new();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    private static readonly string[] DohServers =
    {
        "https://dns.google/resolve?type=A&name=",
        "https://cloudflare-dns.com/dns-query?type=A&name=",
            };

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        h.DefaultRequestHeaders.Accept.ParseAdd("application/dns-json");
        return h;
    }

    public static void ClearCache()
    {
        Cache.Clear();
        Interlocked.Exchange(ref _dohFailures, 0);
    }

    private static int _dohFailures;
    private static bool DohLooksBroken => Volatile.Read(ref _dohFailures) >= 3;

    /// <summary>
    /// DoH-серверы и системный DNS опрашиваются параллельно. Берём первый ответ DoH;
    /// если DoH молчит дольше ~2.5 с (или заблокирован), — ответ системного DNS.
    /// </summary>
    public static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal)) return new[] { literal };
        if (Cache.TryGetValue(host, out var c) && DateTime.UtcNow - c.at < CacheTtl) return c.ips;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var system = SystemResolveAsync(host, cts.Token);
        var ips = Array.Empty<IPAddress>();

        if (!DohLooksBroken)
        {
            var pending = DohServers.Select(s => SafeDohAsync(s + Uri.EscapeDataString(host), cts.Token)).ToList();
            var deadline = Task.Delay(TimeSpan.FromSeconds(2.5), cts.Token);
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending.Cast<Task>().Append(deadline));
                if (done == deadline) break;
                var t = (Task<IPAddress[]>)done;
                pending.Remove(t);
                if (t.Result.Length > 0) { ips = t.Result; break; }
            }
            if (ips.Length > 0) Interlocked.Exchange(ref _dohFailures, 0);
            else Interlocked.Increment(ref _dohFailures);
        }

        if (ips.Length == 0)
        {
            try { ips = await system; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* нет так нет */ }
        }
        cts.Cancel();

        if (ips.Length > 0) Cache[host] = (DateTime.UtcNow, ips);
        return ips;
    }

    private static async Task<IPAddress[]> SystemResolveAsync(string host, CancellationToken ct)
    {
        try { return await System.Net.Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct); }
        catch { return Array.Empty<IPAddress>(); }
    }

    private static async Task<IPAddress[]> SafeDohAsync(string url, CancellationToken ct)
    {
        try { return await QueryDohAsync(url, ct); }
        catch { return Array.Empty<IPAddress>(); }
    }

    private static async Task<IPAddress[]> QueryDohAsync(string url, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var list = new List<IPAddress>();
        if (doc.RootElement.TryGetProperty("Answer", out var answers))
        {
            foreach (var a in answers.EnumerateArray())
            {
                if (a.TryGetProperty("type", out var t) && t.GetInt32() == 1
                    && a.TryGetProperty("data", out var d)
                    && IPAddress.TryParse(d.GetString(), out var ip))
                    list.Add(ip);
            }
        }
        return list.ToArray();
    }
}
