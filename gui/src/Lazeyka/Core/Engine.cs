using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Lazeyka.Core;

public enum EngineState { Stopped, Starting, Running, Error }

/// <summary>Запуск и остановка winws2.exe (движок zapret2), сторож от падений.</summary>
public sealed class Engine : IDisposable
{
    private Process? _proc;
    private readonly object _sync = new();
    private bool _stopping;
    private List<string>? _lastArgs;
    private string? _lastRawArgs;
    private readonly Queue<DateTime> _restarts = new();
    private readonly LinkedList<string> _tail = new();

    public EngineState State { get; private set; } = EngineState.Stopped;
    public string LastError { get; private set; } = "";
    public string LastCommandLine { get; private set; } = "";

    public event Action? StateChanged;

    public bool IsRunning => State == EngineState.Running;

    /// <summary>Запустить с готовыми аргументами. Возвращает true, когда WinDivert реально начал перехват.</summary>
    public async Task<bool> StartAsync(List<string>? args, string? rawArgs, CancellationToken ct)
    {
        await StopAsync();
        if (!Paths.EngineLooksComplete(out var missing))
        {
            Fail($"Не найден файл движка: {missing}. Скачайте полный архив программы из раздела Releases.");
            return false;
        }

        _lastArgs = args;
        _lastRawArgs = rawArgs;
        SetState(EngineState.Starting);

        var psi = new ProcessStartInfo(Paths.Winws2Exe)
        {
            WorkingDirectory = Paths.EngineDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        // winws2 собран под cygwin: отключаем раскрытие * ? [ и кавычек в аргументах.
        psi.Environment["CYGWIN"] = "noglob";
        if (rawArgs != null) psi.Arguments = rawArgs;
        else foreach (var x in args!) psi.ArgumentList.Add(x);

        LastCommandLine = rawArgs != null ? "winws2.exe " + rawArgs : ConfigBuilder.ToDisplay(args!);

        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_tail) _tail.Clear();

        void OnLine(string? line)
        {
            if (line == null) return;
            Log.Engine(line);
            lock (_tail)
            {
                _tail.AddLast(line);
                while (_tail.Count > 30) _tail.RemoveFirst();
            }
            if (line.Contains("windivert initialized", StringComparison.OrdinalIgnoreCase))
                ready.TrySetResult(true);
        }

        Process p;
        try
        {
            p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.Exited += (_, _) =>
            {
                ready.TrySetResult(false);
                OnExited(p);
            };
            _stopping = false;
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            lock (_sync) _proc = p;
        }
        catch (Exception ex)
        {
            Fail($"Не удалось запустить winws2: {ex.Message}");
            return false;
        }

        Log.Info("Запуск: " + LastCommandLine.Replace("\n", ""));
        var timeout = Task.Delay(TimeSpan.FromSeconds(10), ct);
        var done = await Task.WhenAny(ready.Task, timeout);
        if (done == ready.Task && ready.Task.Result)
        {
            SetState(EngineState.Running);
            return true;
        }

        if (ct.IsCancellationRequested)
        {
            await StopAsync();
            ct.ThrowIfCancellationRequested();
        }
        var tail = TailText();
        await StopAsync();
        Fail("Движок не запустился." + (tail.Length > 0 ? "\n\n" + tail : ""));
        return false;
    }

    public Task<bool> RestartLastAsync(CancellationToken ct) =>
        _lastArgs == null && _lastRawArgs == null
            ? Task.FromResult(false)
            : StartAsync(_lastArgs, _lastRawArgs, ct);

    public async Task StopAsync()
    {
        Process? p;
        lock (_sync)
        {
            p = _proc;
            _proc = null;
            _stopping = true;
        }
        if (p != null)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                    await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Остановка winws2: {ex.Message}");
            }
            finally
            {
                p.Dispose();
            }
        }
        if (State != EngineState.Error || p != null) SetState(EngineState.Stopped);
    }

    private void OnExited(Process p)
    {
        int code;
        try { code = p.ExitCode; } catch { code = -1; }
        bool expected;
        lock (_sync)
        {
            expected = _stopping || !ReferenceEquals(_proc, p);
            if (!expected) _proc = null;
        }
        if (expected) return;

        Log.Warn($"winws2 неожиданно завершился (код {code})");
        if (State != EngineState.Running) return; // ещё стартовал — разберётся StartAsync

        // Сторож: перезапускаем, но не чаще 3 раз за 5 минут.
        var now = DateTime.UtcNow;
        while (_restarts.Count > 0 && now - _restarts.Peek() > TimeSpan.FromMinutes(5)) _restarts.Dequeue();
        if (_restarts.Count >= 3)
        {
            Fail("Движок несколько раз упал подряд. Нажмите «Включить» ещё раз или отправьте отчёт.\n\n" + TailText());
            return;
        }
        _restarts.Enqueue(now);
        Log.Info("Сторож: перезапускаю winws2");
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500);
            await RestartLastAsync(CancellationToken.None);
        });
    }

    public string TailText()
    {
        lock (_tail) return string.Join(Environment.NewLine, _tail.TakeLast(12));
    }

    private void Fail(string msg)
    {
        LastError = msg;
        Log.Error(msg);
        SetState(EngineState.Error);
    }

    private void SetState(EngineState s)
    {
        if (State == s) return;
        State = s;
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
    }
}
