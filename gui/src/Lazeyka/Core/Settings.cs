using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Lazeyka.Core;

public sealed class Settings
{
    public bool Autostart { get; set; }
    public bool StartEnabled { get; set; } = true;
    public bool CheckUpdates { get; set; } = true;
    public bool VerboseLog { get; set; }

    /// <summary>Была ли защита включена при выходе — чтобы включиться снова при старте.</summary>
    public bool WasRunning { get; set; }

    /// <summary>Результат автоподбора: id сервиса → id метода. Сервиса нет в словаре — ему обход не нужен.</summary>
    public Dictionary<string, string> Assignments { get; set; } = new();
    /// <summary>Сервисы, которым не подошёл ни один метод.</summary>
    public List<string> Unsolved { get; set; } = new();
    public DateTime? SelectedAt { get; set; }
    public int SelectedWithStrategiesVersion { get; set; }

    /// <summary>Своя командная строка winws2 вместо автоматической (для продвинутых).</summary>
    public bool UseCustomArgs { get; set; }
    public string CustomArgs { get; set; } = "";

    public bool TrayHintShown { get; set; }

    public bool HasSelection => SelectedAt != null;

    public static Settings Load()
    {
        try
        {
            if (File.Exists(Paths.SettingsFile))
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(Paths.SettingsFile), Json.Options);
                if (s != null) return s;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Не удалось прочитать настройки, использую стандартные", ex);
        }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Paths.EnsureDirs();
            var tmp = Paths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json.Options));
            File.Move(tmp, Paths.SettingsFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Не удалось сохранить настройки", ex);
        }
    }
}
