using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace MWC.App.Services;

/// <summary>
/// アプリ設定の読み書き。
/// Apple 原則: ユーザーが理解できる選択肢だけ。技術パラメータを隠す。
/// </summary>
public sealed class SettingsService
{
    private static readonly string ConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MWC", "settings.json");

    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ILogger<SettingsService> _log;
    // ディスク書き込み直列化用。UI スレッドをブロックしないよう Task.Run + lock の組み合わせ。
    private readonly object _saveLock = new();
    // 書き込み順序保証: Save が連続して呼ばれた場合、古いスナップショットが新しい
    // スナップショットを上書きしないようシーケンス番号で最新の書き込みのみ実行する。
    private long _saveSeq;
    private AppSettings _current;

    public AppSettings Current => _current;

    public SettingsService(ILogger<SettingsService> log)
    {
        _log = log;
        _current = Load();
    }

    public bool IsPinned(string ssid) => _current.PinnedNetworks.Contains(ssid);

    /// <summary>
    /// 永続化ファイルから読み込んだ設定を正規化する。
    /// System.Text.Json は JSON の null をプロパティ初期化子より優先するため、
    /// リスト本体が null になり得る。また人手編集や旧版の不具合で null/空要素や
    /// 重複が残っている場合がある。ここでは null リストを空リストへ戻し、
    /// null/空文字列要素と完全一致の重複を除き、有効な要素の元の順序を保持する。
    /// Language も同じ経路で null/空白になり得るため "ja" へ戻す。
    /// "en"/"auto" や未知の言語コードなど空白でない値は前方互換のため保持し、
    /// 解釈は ApplyLanguage 側の既存フォールバックに委ねる。
    /// AutoScanIntervalSeconds は設定 UI の選択肢範囲 [0, 300] にクランプする
    /// (負値は消費側が無効として扱うため 0=無効へ、300 超は UI の最大選択肢 300 へ)。
    /// </summary>
    public static AppSettings NormalizeLoadedSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings with
        {
            Language = string.IsNullOrWhiteSpace(settings.Language) ? "ja" : settings.Language,
            AutoScanIntervalSeconds = Math.Clamp(settings.AutoScanIntervalSeconds, 0, 300),
            PinnedNetworks = NormalizeNetworkList(settings.PinnedNetworks),
            HiddenNetworks = NormalizeNetworkList(settings.HiddenNetworks)
        };
    }

    private static List<string> NormalizeNetworkList(IEnumerable<string?>? networks)
    {
        var normalized = new List<string>();
        if (networks is null) return normalized;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ssid in networks)
        {
            if (string.IsNullOrEmpty(ssid) || !seen.Add(ssid)) continue;
            normalized.Add(ssid);
        }
        return normalized;
    }

    public void TogglePin(string ssid)
    {
        var list = new System.Collections.Generic.List<string>(_current.PinnedNetworks);
        if (!list.Remove(ssid)) list.Add(ssid);
        Save(_current with { PinnedNetworks = list });
    }

    public void HideNetwork(string ssid)
    {
        if (_current.HiddenNetworks.Contains(ssid)) return;
        var list = new System.Collections.Generic.List<string>(_current.HiddenNetworks) { ssid };
        Save(_current with { HiddenNetworks = list });
    }

    public void UnhideNetwork(string ssid)
    {
        if (!_current.HiddenNetworks.Contains(ssid)) return;
        var list = new System.Collections.Generic.List<string>(_current.HiddenNetworks);
        list.Remove(ssid);
        Save(_current with { HiddenNetworks = list });
    }

    public void Save(AppSettings settings)
    {
        _current = settings;           // UI スレッドで即時反映
        var seq = System.Threading.Interlocked.Increment(ref _saveSeq);
        _ = Task.Run(() => Persist(settings, seq));  // ディスク書き込みはバックグラウンドへ
    }

    private void Persist(AppSettings settings, long seq)
    {
        lock (_saveLock)
        {
            // 後続の Save がある場合はこのスナップショットをスキップする
            if (System.Threading.Volatile.Read(ref _saveSeq) != seq) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
                // 一時ファイル経由で原子的に置換し、書き込み中クラッシュでの破損を防ぐ。
                var tmp = ConfigPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Opts));
                File.Move(tmp, ConfigPath, overwrite: true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not ThreadAbortException) { _log.LogError(ex, "Settings save failed"); }
        }
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, Opts) ?? new();
                return NormalizeLoadedSettings(settings);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException and not ThreadAbortException) { _log.LogWarning(ex, "Settings load failed, using defaults"); }
        return new AppSettings();
    }
}

/// <summary>
/// アプリ設定。Apple 流: ユーザーが理解できる粒度のみ公開。
/// 技術的な詳細(WlanAPI タイムアウト値等)はコード定数で管理。
/// </summary>
public sealed record AppSettings
{
    /// <summary>表示モード: Simple(初心者) / Expert(上級者)</summary>
    public DisplayMode DisplayMode { get; init; } = DisplayMode.Simple;

    /// <summary>テーマ: Dark / Light / System</summary>
    public AppTheme Theme { get; init; } = AppTheme.Dark;

    /// <summary>UI 言語</summary>
    public string Language { get; init; } = "ja";

    /// <summary>自動スキャン間隔(秒). 0=無効</summary>
    public int AutoScanIntervalSeconds { get; init; } = 15;

    /// <summary>起動時に自動スキャン</summary>
    public bool ScanOnStartup { get; init; } = true;

    /// <summary>接続通知を表示</summary>
    public bool ShowConnectionNotifications { get; init; } = true;

    /// <summary>初回起動済みフラグ</summary>
    public bool HasCompletedFirstRun { get; init; }

    /// <summary>ピン留めネットワーク(SSID リスト)</summary>
    public System.Collections.Generic.List<string> PinnedNetworks { get; init; } = new();

    /// <summary>ブラックリストネットワーク(非表示)</summary>
    public System.Collections.Generic.List<string> HiddenNetworks { get; init; } = new();
}

public enum DisplayMode { Simple, Expert }
public enum AppTheme { Dark, Light, System, Fluent, Solarized, Nord, Catppuccin }
