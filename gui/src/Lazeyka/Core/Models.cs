using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lazeyka.Core;

// ---------- services.json ----------

public sealed class ServicesFile
{
    public int Version { get; set; }
    public List<ServiceDef> Services { get; set; } = new();
}

public sealed class ServiceDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Letter { get; set; } = "?";
    public string Color { get; set; } = "#888888";
    /// <summary>Домены для хостлиста (поддомены включаются автоматически).</summary>
    public List<string> Hosts { get; set; } = new();
    /// <summary>Что проверять, чтобы понять, работает ли сервис.</summary>
    public List<CheckDef> Checks { get; set; } = new();
}

public sealed class CheckDef
{
    /// <summary>https://... или специальное значение "youtube-video" (видеосервер YouTube для вашего провайдера).</summary>
    public string Url { get; set; } = "";
    /// <summary>"http" — скачать кусок страницы; "tls" — только защищённое подключение.</summary>
    public string Kind { get; set; } = "http";
}

// ---------- strategies.json ----------

public sealed class StrategiesFile
{
    public int Version { get; set; }
    public List<string> LuaInit { get; set; } = new();
    public List<BlobDef> Blobs { get; set; } = new();
    public List<StrategyDef> Strategies { get; set; } = new();
    public ProfileDef? Quic { get; set; }
    public List<ExtraDef> Extras { get; set; } = new();
}

public sealed class BlobDef
{
    public string Name { get; set; } = "";
    public string File { get; set; } = "";
}

public sealed class StrategyDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Args { get; set; } = "";
}

public class ProfileDef
{
    public List<string> WfRawParts { get; set; } = new();
    public string Filter { get; set; } = "";
    public string Args { get; set; } = "";
}

public sealed class ExtraDef : ProfileDef
{
    public string Id { get; set; } = "";
    public List<string> Services { get; set; } = new();
}

// ---------- результаты проверок ----------

public enum ServiceState
{
    Unknown,
    Checking,
    Ok,
    Slow,
    Fail,
    NeedVpn,
}

public enum CheckStage
{
    Ok,
    Dns,
    Tcp,
    Tls,
    Cutoff,
    Timeout,
}

public sealed class TargetResult
{
    public string Url { get; init; } = "";
    public string Host { get; init; } = "";
    public CheckStage Stage { get; init; }
    public long Bytes { get; init; }
    public TimeSpan Time { get; init; }
    public string Detail { get; init; } = "";

    public bool Ok => Stage == CheckStage.Ok;

    public override string ToString() =>
        $"{(Ok ? "OK  " : "FAIL")} {Stage,-7} {Time.TotalMilliseconds,6:0} ms {Bytes,8} B  {Url} {Detail}";
}

public sealed class ServiceResult
{
    public string ServiceId { get; init; } = "";
    public List<TargetResult> Targets { get; init; } = new();
    public ServiceState State { get; init; }

    public string ShortText => State switch
    {
        ServiceState.Ok => "работает",
        ServiceState.Slow => "работает медленно",
        ServiceState.Fail => Targets.Any(t => t.Stage == CheckStage.Cutoff)
            ? "обрывается при загрузке"
            : "не открывается",
        ServiceState.NeedVpn => "заблокирован по IP — нужен VPN",
        ServiceState.Checking => "проверяю…",
        _ => "",
    };

    public static ServiceState Evaluate(IReadOnlyList<TargetResult> targets)
    {
        if (targets.Count == 0) return ServiceState.Unknown;
        if (targets.All(t => t.Ok))
            return targets.Any(t => t.Time.TotalSeconds > 3.5) ? ServiceState.Slow : ServiceState.Ok;
        if (targets.Any(t => t.Ok)) return ServiceState.Slow;
        // Ни одного успешного: если не удалось даже подключиться (TCP) ко всем — это блокировка по IP.
        if (targets.All(t => t.Stage == CheckStage.Tcp)) return ServiceState.NeedVpn;
        return ServiceState.Fail;
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
