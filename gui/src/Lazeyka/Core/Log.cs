using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Lazeyka.Core;

/// <summary>Простой журнал: файл + последние строки в памяти для окна «Журнал».</summary>
public static class Log
{
    private static readonly object Sync = new();
    private static readonly LinkedList<string> Recent = new();
    private const int RecentMax = 800;
    private const long MaxFileSize = 2 * 1024 * 1024;

    public static event Action<string>? LineAdded;

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERR ", msg);
    public static void Error(string msg, Exception ex) => Write("ERR ", $"{msg}: {ex.GetType().Name}: {ex.Message}");

    /// <summary>Строки вывода winws2 — идут в отдельный файл и в общий буфер.</summary>
    public static void Engine(string line)
    {
        var text = $"{DateTime.Now:HH:mm:ss} [winws2] {line}";
        lock (Sync)
        {
            AddRecent(text);
            Append(Paths.EngineLogFile, text);
        }
        LineAdded?.Invoke(text);
    }

    private static void Write(string level, string msg)
    {
        var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {msg}";
        lock (Sync)
        {
            AddRecent(text);
            Append(Paths.LogFile, text);
        }
        LineAdded?.Invoke(text);
    }

    private static void AddRecent(string text)
    {
        Recent.AddLast(text);
        while (Recent.Count > RecentMax) Recent.RemoveFirst();
    }

    private static void Append(string file, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var fi = new FileInfo(file);
            if (fi.Exists && fi.Length > MaxFileSize)
            {
                var old = file + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(file, old);
            }
            File.AppendAllText(file, text + Environment.NewLine, Encoding.UTF8);
        }
        catch
        {
            // журнал не должен ронять программу
        }
    }

    public static string RecentText()
    {
        lock (Sync) return string.Join(Environment.NewLine, Recent);
    }
}
