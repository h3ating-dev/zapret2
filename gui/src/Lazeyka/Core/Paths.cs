using System;
using System.IO;

namespace Lazeyka.Core;

public static class Paths
{
    /// <summary>Папка с программой.</summary>
    public static string AppDir => AppContext.BaseDirectory;

    /// <summary>Папка с движком zapret2 (winws2.exe, WinDivert, lua, фейки).</summary>
    public static string EngineDir => Path.Combine(AppDir, "engine");
    public static string Winws2Exe => Path.Combine(EngineDir, "winws2.exe");
    public static string EngineLuaDir => Path.Combine(EngineDir, "lua");
    public static string FakeDir => Path.Combine(EngineDir, "files", "fake");
    public static string WinDivertFilterDir => Path.Combine(EngineDir, "windivert.filter");

    /// <summary>%LOCALAPPDATA%\Lazeyka — настройки, кэш, журналы.</summary>
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lazeyka");

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string CacheDir => Path.Combine(DataDir, "cache");
    public static string LuaDir => Path.Combine(DataDir, "lua");
    public static string HostsDir => Path.Combine(DataDir, "hosts");
    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string LogFile => Path.Combine(LogDir, "lazeyka.log");
    public static string EngineLogFile => Path.Combine(LogDir, "winws2.log");
    public static string LastResultsFile => Path.Combine(LogDir, "last-check.txt");

    public static void EnsureDirs()
    {
        foreach (var d in new[] { DataDir, CacheDir, LuaDir, HostsDir, LogDir })
            Directory.CreateDirectory(d);
    }

    public static bool EngineLooksComplete(out string missing)
    {
        string[] need =
        {
            Winws2Exe,
            Path.Combine(EngineDir, "cygwin1.dll"),
            Path.Combine(EngineDir, "WinDivert.dll"),
            Path.Combine(EngineDir, "WinDivert64.sys"),
            Path.Combine(EngineLuaDir, "zapret-lib.lua"),
            Path.Combine(EngineLuaDir, "zapret-antidpi.lua"),
        };
        foreach (var f in need)
        {
            if (!File.Exists(f)) { missing = f; return false; }
        }
        missing = "";
        return true;
    }
}
