using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentBoard.Core;

/// <summary>The product's names that end up on disk or in the environment; renaming the product changes them here.</summary>
public static class AppIdentity
{
    /// <summary>The per-user folder under %APPDATA% that holds <see cref="AppConfig.FileName"/>.</summary>
    public const string ProfileFolderName = "AgentBoard";

    /// <summary>When set, the per-user folder is this directory instead (tests, screenshots, portable use).</summary>
    public const string ProfileDirVariable = "AGENTBOARD_PROFILE_DIR";
}

/// <summary>The UI language: a setting value ("system", "zh-TW", "en") and the language it resolves to.</summary>
public static class UiLanguage
{
    public const string System = "system";
    public const string Chinese = "zh-TW";
    public const string English = "en";

    public static readonly IReadOnlyList<string> Supported = [Chinese, English];

    /// <summary>zh-TW or en as set; for "system" (or anything else) Chinese UI cultures get zh-TW, all others en.</summary>
    public static string Resolve(string? setting, CultureInfo uiCulture)
    {
        var set = Supported.FirstOrDefault(l => string.Equals(l, (setting ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        if (set is not null) return set;
        return string.Equals(uiCulture.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase) ? Chinese : English;
    }

    /// <summary>The value to store: one of the supported languages, else "system".</summary>
    public static string Normalize(string? setting) =>
        Supported.FirstOrDefault(l => string.Equals(l, (setting ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) ?? System;
}

/// <summary>
/// The per-user file %APPDATA%\AgentBoard\app-config.json: which data folder to use and the UI language. It is
/// only ever written when the user changes one of them; reading never creates it. Fields this version does not know
/// are kept when it saves, and a file that could not be read is never overwritten.
/// </summary>
public sealed class AppConfig
{
    public const string FileName = "app-config.json";

    JsonObject? _file;

    /// <summary>Why the file could not be read when it was loaded (these are the defaults then), or null.</summary>
    public string? LoadError { get; private set; }

    /// <summary>The data folder (the one with tasks\, records\, ...); '' when not chosen.</summary>
    public string DataRoot { get; set; } = "";

    /// <summary>"system" (the default), "zh-TW" or "en".</summary>
    public string Language { get; set; } = UiLanguage.System;

    /// <summary>AGENTBOARD_PROFILE_DIR when it is set, else %APPDATA%\AgentBoard.</summary>
    public static string ProfileDirectory() =>
        Environment.GetEnvironmentVariable(AppIdentity.ProfileDirVariable) is { Length: > 0 } dir ? Path.GetFullPath(dir)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppIdentity.ProfileFolderName);

    public static string PathIn(string profileDirectory) => Path.Combine(profileDirectory, FileName);

    /// <summary>The file, read only; a missing file gives the defaults, an unreadable one the defaults plus an error.</summary>
    public static (AppConfig Config, string? Error) Load(string profileDirectory)
    {
        var path = PathIn(profileDirectory);
        if (!File.Exists(path)) return (new AppConfig(), null);
        try
        {
            if (PmJson.ReadFile(path) is not JsonObject json) return Unreadable("not a JSON object");
            return (new AppConfig
            {
                _file = json,
                DataRoot = PmJson.Str(json["dataRoot"]).Trim(),
                Language = UiLanguage.Normalize(PmJson.Str(json["language"])),
            }, null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return Unreadable(PmJson.ShortReason(ex));
        }

        static (AppConfig, string?) Unreadable(string reason) => (new AppConfig { LoadError = reason }, reason);
    }

    /// <summary>
    /// Writes the file atomically (creating the folder), keeping fields it does not know. Refuses to replace a file that
    /// could not be read when it was loaded. A file created here gets <paramref name="about"/> as its "_about" note.
    /// </summary>
    public void Save(string profileDirectory, string? about = null)
    {
        var path = PathIn(profileDirectory);
        if (LoadError is not null && File.Exists(path))
            throw new InvalidOperationException($"{FileName} could not be read ({LoadError}), so it is not overwritten");
        var json = (_file is null ? null : PmJson.Parse(PmJson.Serialize(_file)) as JsonObject) ?? new JsonObject(PmJson.NodeOptions);
        if (_file is null && about is { Length: > 0 } && !File.Exists(path)) json[PmJson.AboutKey] = about;
        json["dataRoot"] = DataRoot.Trim();
        json["language"] = UiLanguage.Normalize(Language);
        Directory.CreateDirectory(profileDirectory);
        PmJson.WriteFileAtomic(path, json);
        _file = json;
        LoadError = null;
    }
}
