using System.Diagnostics;
using System.Text.Json;
using VScan.Core.Injection;

namespace VScan.Desktop.Services;

/// <summary>PC 端可配置的注入行为。默认：非 UDI 码也注入；非 UDI 文本优先 GS1 规范串。</summary>
public sealed record DesktopSettings
{
    public bool InjectNonUdi { get; init; } = true;

    public NonUdiTextStrategy NonUdiTextStrategy { get; init; } = NonUdiTextStrategy.Canonical;
}

/// <summary>
/// Desktop 设置文件：%LOCALAPPDATA%\VScan\settings.json。
/// 文件缺失时创建默认文件；读取失败时安全回退到默认值（不覆盖原文件）。
/// 修改配置文件后需重启 PC 程序生效；界面上的“注入非 UDI 码”复选框会写回此文件。
/// </summary>
public sealed class DesktopSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    private readonly string _path;

    public DesktopSettingsStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VScan",
            "settings.json");
    }

    public string FilePath => _path;

    public DesktopSettings LoadOrCreate()
    {
        try
        {
            if (!File.Exists(_path))
            {
                var defaults = new DesktopSettings();
                Save(defaults);
                return defaults;
            }

            string json = File.ReadAllText(_path);
            SettingsFile? file = JsonSerializer.Deserialize<SettingsFile>(json, JsonOptions);
            if (file is null)
            {
                return new DesktopSettings();
            }

            return new DesktopSettings
            {
                InjectNonUdi = file.InjectNonUdi,
                NonUdiTextStrategy = ParseStrategy(file.NonUdiTextStrategy),
            };
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[VScan] 读取设置失败，使用默认值: {exception.Message}");
            return new DesktopSettings();
        }
    }

    public void Save(DesktopSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        try
        {
            var file = new SettingsFile
            {
                InjectNonUdi = settings.InjectNonUdi,
                NonUdiTextStrategy = settings.NonUdiTextStrategy == NonUdiTextStrategy.RawText ? "raw" : "canonical",
            };

            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(file, JsonOptions));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[VScan] 保存设置失败: {exception.Message}");
        }
    }

    /// <summary>配置值：canonical（GS1 规范串优先）/ raw（解码原文）；未知值回退默认。</summary>
    private static NonUdiTextStrategy ParseStrategy(string? value)
        => value?.Trim().ToLowerInvariant() switch
        {
            "raw" or "rawtext" => NonUdiTextStrategy.RawText,
            _ => NonUdiTextStrategy.Canonical,
        };

    private sealed class SettingsFile
    {
        public bool InjectNonUdi { get; init; } = true;

        public string? NonUdiTextStrategy { get; init; }
    }
}
