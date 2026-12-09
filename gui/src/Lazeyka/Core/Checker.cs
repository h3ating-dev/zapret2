using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Lazeyka.Core;

/// <summary>
/// Проверка доступности сервисов «как браузер»: DNS → TCP → TLS → скачать кусок страницы.
/// Обычный ping тут бесполезен: DPI его не трогает, режется именно подключение к сайту.
/// </summary>
public sealed class Checker
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(4);
    public static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(7);
    /// <summary>Скачиваем больше 64 КБ, чтобы поймать блокировку «обрыв после ~16 КБ».</summary>
    public const int EnoughBytes = 64 * 1024;
    private const int Parallel = 16;

    private string? _youtubeNode;

    /// <summary>Проверить пачку сервисов параллельно.</summary>
    public async Task<Dictionary<string, ServiceResult>> CheckAsync(
        IEnumerable<ServiceDef> services, CancellationToken ct, Action<ServiceResult>? onService = null)
    {
        var list = services.ToList();
        if (list.Any(s => s.Checks.Any(c => c.Url == "youtube-video")))
            await EnsureYoutubeNodeAsync(ct);

        using var gate = new SemaphoreSlim(Parallel);
        var tasks = list.Select(async svc =>
        {
            var targetTasks = svc.Checks.Select(async c =>
            {
                await gate.WaitAsync(ct);
                try { return await CheckTargetAsync(c, ct); }
                finally { gate.Release(); }
            });
            var targets = (await Task.WhenAll(targetTasks)).ToList();
            var r = new ServiceResult
            {
                ServiceId = svc.Id,
                Targets = targets,
                State = ServiceResult.Evaluate(targets),
            };
            onService?.Invoke(r);
            return r;
        });
        var results = await Task.WhenAll(tasks);
        return results.ToDictionary(r => r.ServiceId);
    }

    public async Task<TargetResult> CheckTargetAsync(CheckDef check, CancellationToken ct)
    {
        var url = check.Url == "youtube-video"
            ? $"https://rr1---{_youtubeNode ?? FallbackYoutubeNode}.googlevideo.com/"
            : check.Url;
        var uri = new Uri(url);
        var host = uri.Host;
        var sw = Stopwatch.StartNew();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TotalTimeout);

        IPAddress[] ips;
        try { ips = await Dns.ResolveAsync(host, cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { ips = Array.Empty<IPAddress>(); }
        if (ips.Length == 0)
            return Result(url, host, CheckStage.Dns, 0, sw, "не удалось узнать IP");

        // Пробуем до двух адресов: один IP может быть мёртв сам по себе.
        TargetResult? last = null;
        foreach (var ip in ips.Take(2))
        {
            last = await CheckIpAsync(url, uri, ip, check.Kind, sw, cts.Token, ct);
            if (last.Ok || last.Stage != CheckStage.Tcp) break;
        }
        return last!;
    }

    private static async Task<TargetResult> CheckIpAsync(
        string url, Uri uri, IPAddress ip, string kind, Stopwatch sw, CancellationToken token, CancellationToken outer)
    {
        var host = uri.Host;
        using var tcp = new TcpClient(ip.AddressFamily);
        tcp.NoDelay = true;

        // 1. TCP
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            connectCts.CancelAfter(ConnectTimeout);
            await tcp.ConnectAsync(ip, uri.Port, connectCts.Token);
        }
        catch (Exception ex) when (!outer.IsCancellationRequested)
        {
            return Result(url, host, CheckStage.Tcp, 0, sw, $"{ip}: {Short(ex)}");
        }

        // 2. TLS (тут DPI чаще всего и рвёт соединение — по имени сайта в ClientHello)
        // Цепочку сертификатов не придираемся (антивирусы любят подменять), но сертификат
        // на чужое имя — это заглушка провайдера, а не настоящий сайт.
        using var ssl = new SslStream(tcp.GetStream(), false,
            (_, _, _, errors) => (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0);
        try
        {
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 },
            }, token);
        }
        catch (Exception ex) when (!outer.IsCancellationRequested)
        {
            return Result(url, host, CheckStage.Tls, 0, sw, $"{ip}: TLS {Short(ex)}");
        }

        if (kind == "tls")
            return Result(url, host, CheckStage.Ok, 0, sw, $"{ip}");

        // 3. HTTP: скачиваем до EnoughBytes или до конца ответа
        long total = 0;
        try
        {
            var req = $"GET {uri.PathAndQuery} HTTP/1.1\r\nHost: {host}\r\n" +
                      "User-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36\r\n" +
                      "Accept: */*\r\nAccept-Encoding: identity\r\nConnection: close\r\n\r\n";
            await ssl.WriteAsync(Encoding.ASCII.GetBytes(req), token);
            var buf = new byte[16384];
            while (total < EnoughBytes)
            {
                var n = await ssl.ReadAsync(buf, token);
                if (n == 0) break; // сервер закрыл соединение — ответ получен целиком
                if (total == 0 && !(n >= 5 && Encoding.ASCII.GetString(buf, 0, 5) == "HTTP/"))
                    return Result(url, host, CheckStage.Tls, n, sw, $"{ip}: странный ответ");
                total += n;
            }
            return Result(url, host, CheckStage.Ok, total, sw, $"{ip}");
        }
        catch (Exception ex) when (!outer.IsCancellationRequested)
        {
            // Данные шли, а потом всё оборвалось/зависло — типичный «обрыв после N КБ».
            var stage = total > 0 ? CheckStage.Cutoff : CheckStage.Tls;
            return Result(url, host, stage, total, sw, $"{ip}: оборвалось на {total / 1024} КБ ({Short(ex)})");
        }
    }

    // ---------- видеосервер YouTube ----------

    private const string FallbackYoutubeNode = "sn-gvnuxaxjvh-o8ge";
    private static readonly Regex NodeRx = new(@"rr\d+---(sn-[a-z0-9\-]+)\.googlevideo\.com", RegexOptions.IgnoreCase);
    private bool _youtubeNodeIsReal;
    private DateTime _youtubeNodeLastTry = DateTime.MinValue;

    /// <summary>
    /// YouTube раздаёт видео с серверов вида rrN---sn-XXXX.googlevideo.com — своих для каждого провайдера.
    /// 1) redirector.googlevideo.com/report_mapping называет кластер («lax02s29»), а имя сервера получается
    ///    из него простой подстановкой символов («sn-a5m7lnly»);
    /// 2) запасной путь — найти ссылку на видеосервер на странице ролика.
    /// Если не вышло (YouTube заблокирован), берём запасной сервер и пробуем снова не чаще раза в 2 минуты.
    /// </summary>
    private async Task EnsureYoutubeNodeAsync(CancellationToken ct)
    {
        if (_youtubeNodeIsReal) return;
        if (_youtubeNode != null && DateTime.UtcNow - _youtubeNodeLastTry < TimeSpan.FromMinutes(2)) return;
        _youtubeNodeLastTry = DateTime.UtcNow;

        string? node = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            var text = await DataStore.Http.GetStringAsync("https://redirector.googlevideo.com/report_mapping?di=no", cts.Token);
            var m = ClusterRx.Match(text);
            if (m.Success) node = ClusterToNode(m.Groups[1].Value);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log.Warn($"redirector YouTube недоступен: {ex.Message}"); }

        if (node == null)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(8));
                using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get,
                    "https://www.youtube.com/watch?v=jNQXAC9IVRw");
                req.Headers.TryAddWithoutValidation("User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
                using var resp = await DataStore.Http.SendAsync(req, cts.Token);
                var html = await resp.Content.ReadAsStringAsync(cts.Token);
                node = NodeRx.Matches(html)
                    .Select(m => m.Groups[1].Value.ToLowerInvariant())
                    .GroupBy(x => x)
                    .OrderByDescending(g => g.Count())
                    .Select(g => g.Key)
                    .FirstOrDefault();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Log.Warn($"Страница YouTube недоступна: {ex.Message}"); }
        }

        if (node != null)
        {
            _youtubeNode = node;
            _youtubeNodeIsReal = true;
            Log.Info($"Видеосервер YouTube для вашего провайдера: rr1---{node}.googlevideo.com");
            return;
        }
        Log.Warn("Видеосервер YouTube не определился, беру запасной");
        _youtubeNode ??= FallbackYoutubeNode;
    }

    private static readonly Regex ClusterRx = new(@"=>\s*([a-z0-9\-]+)", RegexOptions.IgnoreCase);
    private const string ClusterCipher = "uzpkfa50vqlgb61wrmhc72xsnid83ytoje94";
    private const string ClusterPlain = "0123456789abcdefghijklmnopqrstuvwxyz";

    /// <summary>«lax02s29» → «sn-a5m7lnly»: каждый символ имени кластера заменяется по таблице.</summary>
    public static string ClusterToNode(string cluster)
    {
        var sb = new StringBuilder("sn-");
        foreach (var ch in cluster.ToLowerInvariant())
        {
            var i = ClusterCipher.IndexOf(ch);
            sb.Append(i >= 0 ? ClusterPlain[i] : ch);
        }
        return sb.ToString();
    }

    private static TargetResult Result(string url, string host, CheckStage stage, long bytes, Stopwatch sw, string detail) =>
        new() { Url = url, Host = host, Stage = stage, Bytes = bytes, Time = sw.Elapsed, Detail = detail };

    private static string Short(Exception ex)
    {
        var e = ex;
        while (e.InnerException != null) e = e.InnerException;
        return e switch
        {
            OperationCanceledException => "таймаут",
            SocketException se => se.SocketErrorCode.ToString(),
            IOException io => io.Message,
            _ => e.GetType().Name,
        };
    }
}
