using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MWC.Core.Services;

/// <summary>
/// ネットワーク接続履歴を管理する。
/// Apple iOS の "最近接続したネットワーク" に相当。
///
/// 保存: %LocalAppData%/MWC/history.json
/// 最大: 500件 (90日分を収容)
/// 用途: JumpList、最近使ったネットワーク表示、接続優先度
/// </summary>
public sealed class NetworkHistoryService
{
    private const int MaxEntries = 500;       // 90日分を収容
    private const int RetentionDays = 90;
    /// <summary>既定の保存先。ユーザーごとの LocalApplicationData 配下。</summary>
    public static string DefaultHistoryPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MWC", "history.json");

    private static readonly JsonSerializerOptions JsonWriteOptions = new() { WriteIndented = false };

    /// <summary>
    /// 実際の保存先。既定は <see cref="DefaultHistoryPath"/>。
    ///
    /// **なぜインスタンスごとに持つのか**: 以前は `static readonly` の固定パスだったため、
    /// 同一プロセス内の全インスタンスが同じファイルを共有していた。テストは互いの
    /// 書き込みを読んでしまい、`NetworkHistoryService_ConcurrentWrites_ThreadSafe` が
    /// 他テストの SSID を拾って落ちていた (2026-08 に初めてテストを実行して判明)。
    /// xunit は既定でテストクラスを並列実行するため、これは実際には**不定期に落ちる**
    /// 不具合になる。コンストラクタで差し替え可能にし、テストは一時ディレクトリを使う。
    /// 引数を省略した既存の呼び出しは従来どおり動く (後方互換)。
    /// </summary>
    private readonly string HistoryPath;

    private readonly List<ConnectionHistoryEntry> _entries;
    private readonly ILogger<NetworkHistoryService> _log;
    // _entries 保護用。net9.0 / netstandard2.0 双方でビルドできるよう object lock を使用
    // (System.Threading.Lock は net9.0 専用のため netstandard2.0 でビルド不能)。
    private readonly object _lock = new();
    // ファイル書き込みの直列化用。_lock とは分離し、ディスク I/O 中に
    // 読み取り(_lock)をブロックしないようにする。
    private readonly object _saveLock = new();

    /// <summary>コンストラクタ。永続化ファイルがあれば読み込む。
    /// logger 省略時は NullLogger を使う (テスト容易性のため)。</summary>
    /// <param name="log">ロガー。省略時は NullLogger。</param>
    /// <param name="historyPath">
    /// 履歴ファイルの保存先。省略時は <see cref="DefaultHistoryPath"/>。
    /// テストは一時パスを渡して互いの状態から隔離すること。
    /// </param>
    public NetworkHistoryService(ILogger<NetworkHistoryService>? log = null, string? historyPath = null)
    {
        _log = log ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<NetworkHistoryService>.Instance;
        HistoryPath = historyPath ?? DefaultHistoryPath;
        _entries = Load();
    }

    /// <summary>接続試行を履歴に記録する。成功 / 失敗どちらも保存。</summary>
    public void RecordConnection(string ssid, bool success)
    {
        List<ConnectionHistoryEntry> snapshot;
        lock (_lock)
        {
            var existing = _entries.FirstOrDefault(e => e.Ssid == ssid);
            if (existing is not null)
            {
                _entries.Remove(existing);
                _entries.Insert(0, existing with
                {
                    LastConnected = DateTimeOffset.UtcNow,
                    ConnectCount  = success ? SaturatingIncrement(existing.ConnectCount) : existing.ConnectCount,
                    FailCount     = success ? existing.FailCount : SaturatingIncrement(existing.FailCount)
                });
            }
            else
            {
                _entries.Insert(0, new ConnectionHistoryEntry(
                    Ssid:          ssid,
                    LastConnected: DateTimeOffset.UtcNow,
                    ConnectCount:  success ? 1 : 0,
                    FailCount:     success ? 0 : 1));
            }

            // 90日超のエントリを自動削除
            var cutoff = DateTimeOffset.UtcNow.AddDays(-RetentionDays);
            _entries.RemoveAll(e => e.LastConnected < cutoff);

            if (_entries.Count > MaxEntries)
                _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);

            snapshot = new List<ConnectionHistoryEntry>(_entries);
        }
        Save(snapshot);
    }

    /// <summary>直近 n 件の接続履歴を返す。</summary>
    public IReadOnlyList<ConnectionHistoryEntry> GetRecent(int n = 10)
    {
        lock (_lock)
        {
            return _entries.Take(n).ToList();
        }
    }

    /// <summary>直近 n 件の SSID 一覧を返す (JumpList 等に利用)。</summary>
    public IReadOnlyList<string> GetRecentSsids(int n = 10)
    {
        lock (_lock) { return _entries.Take(n).Select(e => e.Ssid).ToList(); }
    }

    /// <summary>指定 SSID の履歴エントリを取得する。存在しなければ null。</summary>
    public ConnectionHistoryEntry? GetEntry(string ssid)
    {
        lock (_lock) { return _entries.FirstOrDefault(e => e.Ssid == ssid); }
    }


    /// <summary>指定日数分の接続統計を返す</summary>
    public NetworkStatsSummary GetStats(int days = 30)
    {
        if (days <= 0) throw new ArgumentOutOfRangeException(nameof(days), days, "days must be positive");
        var since = DateTimeOffset.UtcNow.AddDays(-days);
        List<ConnectionHistoryEntry> recent;
        lock (_lock) { recent = _entries.Where(e => e.LastConnected >= since).ToList(); }
        return new NetworkStatsSummary(
            Period:        TimeSpan.FromDays(days),
            TotalConnects: SaturatingSum(recent.Select(e => e.ConnectCount)),
            TotalFails:    SaturatingSum(recent.Select(e => e.FailCount)),
            UniqueNetworks: recent.Count,
            TopSsid:       recent.OrderByDescending(e => e.ConnectCount)
                                 .ThenBy(e => e.Ssid, StringComparer.Ordinal)
                                 .FirstOrDefault()?.Ssid);
    }

    /// <summary>
    /// 最も頻繁に接続するSSID上位N件。
    /// 並びは決定的にする: 接続回数の降順、同数なら SSID の昇順 (Ordinal)。
    /// タイブレークが無いと同数の順序が内部リスト順 (直近接続順) に依存し、
    /// 同じデータでも表示順が変わってしまう。
    /// </summary>
    public IReadOnlyList<string> GetFrequentSsids(int n = 5)
    {
        lock (_lock)
        {
            return _entries
                .OrderByDescending(e => e.ConnectCount)
                .ThenBy(e => e.Ssid, StringComparer.Ordinal)
                .Take(n)
                .Select(e => e.Ssid)
                .ToList();
        }
    }

    /// <summary>履歴全件(フィルタなし)</summary>
    public IReadOnlyList<ConnectionHistoryEntry> GetAll()
    {
        lock (_lock) { return _entries.ToList().AsReadOnly(); }
    }

    /// <summary>保存済みエントリ数</summary>
    public int Count { get { lock (_lock) { return _entries.Count; } } }

    public void Forget(string ssid)
    {
        List<ConnectionHistoryEntry> snapshot;
        lock (_lock) { _entries.RemoveAll(e => e.Ssid == ssid); snapshot = new List<ConnectionHistoryEntry>(_entries); }
        Save(snapshot);
    }

    public void ClearAll()
    {
        List<ConnectionHistoryEntry> snapshot;
        lock (_lock) { _entries.Clear(); snapshot = new List<ConnectionHistoryEntry>(_entries); }
        Save(snapshot);
    }

    private List<ConnectionHistoryEntry> Load()
    {
        if (!File.Exists(HistoryPath)) return new();
        try
        {
            var json = File.ReadAllText(HistoryPath);
            var list = JsonListLoadHelper.DeserializeEntries<ConnectionHistoryEntry>(json, out var skippedInvalid);
            if (list is null) return new();

            var result = new List<ConnectionHistoryEntry>(list.Count);
            var seenSsids = new HashSet<string>(StringComparer.Ordinal);
            var skippedNulls = 0;
            var skippedDuplicates = 0;
            foreach (var entry in list)
            {
                if (entry is null)
                {
                    skippedNulls++;
                    continue;
                }
                var normalized = NormalizeLoadedEntry(entry);
                if (!seenSsids.Add(normalized.Ssid))
                {
                    skippedDuplicates++;
                    continue;
                }
                result.Add(normalized);
            }

            var skippedOverLimit = 0;
            if (result.Count > MaxEntries)
            {
                skippedOverLimit = result.Count - MaxEntries;
                result.RemoveRange(MaxEntries, result.Count - MaxEntries);
            }

            var skipped = skippedNulls + skippedDuplicates + skippedOverLimit + skippedInvalid;
            if (skipped > 0)
            {
                _log.LogWarning(
                    "Skipped {SkippedCount} history entries in {Path}: {NullCount} null, {DuplicateCount} duplicate SSID, {OverLimitCount} over limit, {InvalidCount} invalid",
                    skipped, HistoryPath, skippedNulls, skippedDuplicates, skippedOverLimit, skippedInvalid);
            }
            return result;
        }
        catch (JsonException ex)
        {
            // 破損ファイルは黙って上書きせず .corrupt に退避(復旧/調査可能にする)。
            _log.LogWarning(ex, "History file corrupted, moved to {Path}.corrupt", HistoryPath);
            try { File.Move(HistoryPath, HistoryPath + ".corrupt", overwrite: true); }
            catch (IOException moveEx)             { _log.LogDebug(moveEx, "Could not move corrupted history file to .corrupt"); }
            catch (UnauthorizedAccessException moveEx) { _log.LogDebug(moveEx, "Could not move corrupted history file to .corrupt"); }
            return new();
        }
        catch (IOException ex) { _log.LogWarning(ex, "Failed to read history file {Path}", HistoryPath); return new(); }
        catch (UnauthorizedAccessException ex) { _log.LogWarning(ex, "Access denied reading history file {Path}", HistoryPath); return new(); }
    }

    private static ConnectionHistoryEntry NormalizeLoadedEntry(ConnectionHistoryEntry entry)
        => entry with
        {
            ConnectCount = Math.Max(0, entry.ConnectCount),
            FailCount = Math.Max(0, entry.FailCount)
        };

    private static int SaturatingIncrement(int value)
        => value == int.MaxValue ? int.MaxValue : value + 1;

    private static int SaturatingSum(IEnumerable<int> values)
    {
        long total = 0;
        foreach (var value in values)
        {
            total += value;
            if (total >= int.MaxValue) return int.MaxValue;
        }
        return (int)total;
    }

    // スナップショットをディスクへ書き込む。_lock の外で呼び、I/O 中に
    // 読み取りをブロックしない。_saveLock で書き込み同士のみ直列化する。
    private void Save(List<ConnectionHistoryEntry> snapshot)
    {
        lock (_saveLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
                // 一時ファイルへ書いてから置換し、書き込み中クラッシュでの破損を防ぐ。
                var tmp = HistoryPath + ".tmp";
                File.WriteAllText(tmp,
                    JsonSerializer.Serialize(snapshot, JsonWriteOptions));
                File.Move(tmp, HistoryPath, overwrite: true);
            }
            catch (IOException ex) { _log.LogWarning(ex, "Failed to save history file {Path}", HistoryPath); }
            catch (UnauthorizedAccessException ex) { _log.LogWarning(ex, "Access denied saving history file {Path}", HistoryPath); }
        }
    }
}

public sealed record ConnectionHistoryEntry(
    string         Ssid,
    DateTimeOffset LastConnected,
    int            ConnectCount,
    int            FailCount)
{
    // Core 層は App の L.cs に依存できないため英語のニュートラル表記。
    // App 層での表示は ViewModel で LastConnected を直接フォーマットすること。
    public string LastConnectedLabel
    {
        get
        {
            var diff = DateTimeOffset.UtcNow - LastConnected;
            if (diff.TotalMinutes < 1)  return "just now";
            if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes}m ago";
            if (diff.TotalHours   < 24) return $"{(int)diff.TotalHours}h ago";
            if (diff.TotalDays    < 7)  return $"{(int)diff.TotalDays}d ago";
            return LastConnected.LocalDateTime.ToString("yyyy/M/d", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
    public bool HasFailures => FailCount > 0;
}

/// <summary>ネットワーク接続統計サマリ</summary>
public sealed record NetworkStatsSummary(
    TimeSpan Period,
    int      TotalConnects,
    int      TotalFails,
    int      UniqueNetworks,
    string?  TopSsid)
{
    public double SuccessRate =>
        (long)TotalConnects + TotalFails > 0
            ? TotalConnects / ((double)TotalConnects + TotalFails)
            : 1.0;
}
