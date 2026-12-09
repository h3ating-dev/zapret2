using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Lazeyka.Core;

namespace Lazeyka.UI;

/// <summary>Карточка сервиса в главном окне.</summary>
public sealed class ServiceVM : INotifyPropertyChanged
{
    private static readonly Brush OkBrush = Freeze(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly Brush WarnBrush = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly Brush FailBrush = Freeze(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly Brush BusyBrush = Freeze(Color.FromRgb(0x3B, 0x82, 0xF6));
    private static readonly Brush IdleBrush = Freeze(Color.FromRgb(0x6B, 0x72, 0x80));

    public ServiceVM(ServiceDef def)
    {
        Def = def;
        Badge = Freeze((Color)ColorConverter.ConvertFromString(def.Color));
    }

    public ServiceDef Def { get; }
    public string Id => Def.Id;
    public string Name => Def.Name;
    public string Letter => Def.Letter;
    public Brush Badge { get; }

    private ServiceState _state = ServiceState.Unknown;
    public ServiceState State
    {
        get => _state;
        private set { _state = value; OnChanged(); OnChanged(nameof(Dot)); OnChanged(nameof(IsChecking)); }
    }

    private string _statusText = "ещё не проверялся";
    public string StatusText
    {
        get => _statusText;
        private set { _statusText = value; OnChanged(); }
    }

    private string _details = "";
    public string Details
    {
        get => _details;
        private set { _details = value; OnChanged(); }
    }

    public ServiceResult? LastResult { get; private set; }

    public bool IsChecking => State == ServiceState.Checking;

    public Brush Dot => State switch
    {
        ServiceState.Ok => OkBrush,
        ServiceState.Slow => WarnBrush,
        ServiceState.Fail or ServiceState.NeedVpn => FailBrush,
        ServiceState.Checking => BusyBrush,
        _ => IdleBrush,
    };

    public void SetChecking()
    {
        State = ServiceState.Checking;
        StatusText = "проверяю…";
    }

    public void SetIdle(string text)
    {
        State = ServiceState.Unknown;
        StatusText = text;
    }

    public void SetResult(ServiceResult r)
    {
        LastResult = r;
        State = r.State;
        StatusText = r.ShortText;
        Details = string.Join("\n", r.Targets.Select(t =>
            $"{(t.Ok ? "✓" : "✗")} {t.Host} — {StageText(t)} ({t.Time.TotalSeconds:0.0} с)"));
    }

    private static string StageText(TargetResult t) => t.Stage switch
    {
        CheckStage.Ok => t.Bytes > 0 ? $"ок, {t.Bytes / 1024} КБ" : "ок",
        CheckStage.Dns => "не нашёлся адрес",
        CheckStage.Tcp => "не подключиться (блок по IP?)",
        CheckStage.Tls => "соединение сброшено (DPI)",
        CheckStage.Cutoff => $"оборвалось на {t.Bytes / 1024} КБ",
        CheckStage.Timeout => "таймаут",
        _ => t.Stage.ToString(),
    };

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Brush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
