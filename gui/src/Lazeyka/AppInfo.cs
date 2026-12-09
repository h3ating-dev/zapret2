using System;
using System.Reflection;

namespace Lazeyka;

/// <summary>Общие константы программы. Имя репозитория — в одном месте.</summary>
public static class AppInfo
{
    public const string Name = "Лазейка";
    public const string Repo = "h3ating-dev/lazeyka";
    public const string Branch = "master";
    public const string UpstreamRepo = "bol-van/zapret2";

    public static string RepoUrl => $"https://github.com/{Repo}";
    public static string UpstreamUrl => $"https://github.com/{UpstreamRepo}";
    public static string ReleasesUrl => $"https://github.com/{Repo}/releases";

    /// <summary>Откуда скачивать свежие services.json / strategies.json. Пробуются по очереди.</summary>
    public static string[] DataMirrors => new[]
    {
        $"https://raw.githubusercontent.com/{Repo}/{Branch}/gui/data/",
        $"https://cdn.jsdelivr.net/gh/{Repo}@{Branch}/gui/data/",
    };

    public static Version Version =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    public static string VersionText => $"{Version.Major}.{Version.Minor}.{Version.Build}";
}
