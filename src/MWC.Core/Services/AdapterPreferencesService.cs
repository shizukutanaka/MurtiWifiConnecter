using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MWC.Core.Services;

/// <summary>
/// 子機(無線アダプター)ごとの接続好み設定。
/// 同じPCに複数子機がある場合の「使い分け」をサポートする。
///
/// ユースケース:
///   - 子機A(内蔵): 自宅WiFi に自動接続
///   - 子機B(USB): モバイルルーター専用
///   - 子機C(USB): 5GHz帯のみ使用
///
/// 保存先: %LocalAppData%/MWC/adapters.json
/// </summary>
public sealed class AdapterPreferencesService
{
    /// <summary>既定の保存先。ユーザーごとの LocalApplicationData 配下。</summary>
    public static string DefaultConfigPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MWC", "adapters.json");

    /// <summary>
    /// 実際の保存先。既定は <see cref="DefaultConfigPath"/>。
    /// テストでは実ユーザーのファイルを汚染しないよう一時パスを注入する。
    /// </summary>
    private readonly string ConfigPath;

    private static readonly JsonSerializerOptions JsonWriteOptions = new() { WriteIndented = true };

    private readonly Dictionary<Guid, AdapterPreferences> _store;
    private readonly ILogger<AdapterPreferencesService> _log;
    // _store 保護用。AutoReconnectService(バックグラウンド)が Get/PickBestSsid で読み取る一方、
    // UI スレッドが Save するため、ロック無しでは Dictionary の並行読み書きで
    // InvalidOperationException("collection was modified") やデータ破損が起きうる。
    private readonly object _lock = new();
    // ディスク書き込み直列化用。_lock とは分離し、I/O 中に読み取りをブロックしない。
    private readonly object _saveLock = new();

    /// <summary>コンストラクタ。永続化ファイルから設定を読み込む。
    /// logger 省略時は NullLogger を使う (テスト容易性のため)。</summary>
    /// <param name="log">ロガー。省略時は NullLogger。</param>
    /// <param name="configPath">
    /// 設定ファイルの保存先。省略時は <see cref="DefaultConfigPath"/>。
    /// テストは実ユーザーのファイルを汚染しないよう一時パスを渡す。
    /// </param>
    public AdapterPreferencesService(ILogger<AdapterPreferencesService>? log = null, string? configPath = null)
    {
        _log = log ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AdapterPreferencesService>.Instance;
        ConfigPath = configPath ?? DefaultConfigPath;
        _store = Load();
    }

    public AdapterPreferences Get(Guid adapterId)
    {
        lock (_lock)
        {
            return _store.TryGetValue(adapterId, out var p) ? p
                : new AdapterPreferences { AdapterId = adapterId };
        }
    }

    public void Save(AdapterPreferences prefs)
    {
        var normalized = NormalizePreferences(prefs);
        List<AdapterPreferences> snapshot;
        lock (_lock)
        {
            _store[normalized.AdapterId] = normalized;
            snapshot = _store.Values.ToList();
        }
        Persist(snapshot);
    }

    public IReadOnlyList<AdapterPreferences> All()
    {
        lock (_lock) { return _store.Values.ToList(); }
    }

    /// <summary>子機Aで使ったSSIDを子機Bに自動共有(任意)</summary>
    public void PinSsid(Guid adapterId, string ssid)
    {
        var p   = Get(adapterId);
        var pin = new List<string>(p.PinnedSsids);
        if (!pin.Contains(ssid))
        {
            pin.Insert(0, ssid);
            if (pin.Count > 20) pin.RemoveRange(20, pin.Count - 20);
            Save(p with { PinnedSsids = pin });
        }
    }

    public void UnpinSsid(Guid adapterId, string ssid)
    {
        var p = Get(adapterId);
        if (p.PinnedSsids.Contains(ssid))
            Save(p with { PinnedSsids = p.PinnedSsids.Where(s => s != ssid).ToList() });
    }

    public void SetAutoConnectPriority(Guid adapterId, IReadOnlyList<string> orderedSsids)
        => Save(Get(adapterId) with { AutoConnectPriority = orderedSsids });

    public void SetBandFilter(Guid adapterId, BandPreference band)
        => Save(Get(adapterId) with { PreferredBand = band });

    public void SetEnabled(Guid adapterId, bool enabled)
        => Save(Get(adapterId) with { IsEnabled = enabled });

    public void SetLabel(Guid adapterId, string? label)
        => Save(Get(adapterId) with { CustomLabel = label });

    /// <summary>
    /// フェイルオーバー(退避先)設定。退避先が循環を作る場合は設定を無効化して保存する。
    ///
    /// 循環が有害な理由: フェイルオーバーは「他の子機へ退避する」ことが定義であり、
    /// A→A(自己参照)や A→B→A(相互参照)は定義上の矛盾。AdapterFailoverService は
    /// 全アダプターを独立に走査するため、相互参照が設定されると両方の切断時に互いへ
    /// 接続を試み、無意味なスキャン・接続・通知が双方向に発生する。
    /// 信頼性工学では循環依存は「要求がループしてリソースを消費し最終的にタイムアウトする」
    /// 既知の障害パターンで、対策は「書き込み時点で検出して防ぐ」こと。
    ///
    /// UI (AdapterPreferencesDialog) は候補一覧から自分自身を除外しているが、
    /// 本サービスは Core にあり sdk/MWC.SDK.csproj 経由で外部にも出荷されるため、
    /// ドメイン不変条件は UI ではなくここで守る。
    ///
    /// 例外は投げない (CLAUDE.md: 業務失敗は Result、例外はバグ用)。
    /// 不正な設定は「フェイルオーバー無効」という健全な状態へ正規化する。
    /// </summary>
    public void SetFailover(Guid adapterId, Guid? failoverAdapterId, bool enabled)
    {
        if (failoverAdapterId is Guid target && WouldCreateCycle(adapterId, target))
        {
            _log.LogWarning(
                "Failover {From} → {To} rejected: would create a cycle. Failover disabled for this adapter.",
                adapterId, target);
            Save(Get(adapterId) with { FailoverAdapterId = null, EnableFailover = false });
            return;
        }

        Save(Get(adapterId) with { FailoverAdapterId = failoverAdapterId, EnableFailover = enabled });
    }

    /// <summary>
    /// adapterId → target のフェイルオーバー辺を追加すると循環が生じるかを判定する。
    /// target から既存の辺を辿り、adapterId に戻れば循環。自己参照 (target == adapterId) は
    /// 循環長 1 として同じ経路で検出される。
    /// 訪問済み集合により、既存データが既に循環を含んでいても無限ループしない。
    /// </summary>
    private bool WouldCreateCycle(Guid adapterId, Guid target)
    {
        lock (_lock)
        {
            var visited = new HashSet<Guid>();
            var current = target;
            while (visited.Add(current))
            {
                if (current == adapterId) return true;
                if (!_store.TryGetValue(current, out var p)
                    || p.FailoverAdapterId is not Guid next)
                    return false;
                current = next;
            }
            return false;  // 既存データ内の循環に到達 (この辺自体は adapterId に戻らない)
        }
    }

    public void SetFilterPreset(Guid adapterId, bool showSecuredOnly, bool showFavoritesFirst)
        => Save(Get(adapterId) with { ShowSecuredOnly = showSecuredOnly, ShowFavoritesFirst = showFavoritesFirst });


    /// <summary>この子機で自動再接続が有効か(IsEnabled かつ候補SSIDが1件以上設定されているか)</summary>
    public bool IsAutoReconnectEnabled(Guid adapterId)
    {
        var p = Get(adapterId);
        return p.IsEnabled && (p.PinnedSsids.Count > 0 || p.AutoConnectPriority.Count > 0);
    }

    /// <summary>
    /// ピン留めSSID + 優先順位から、圏内の最適SSIDを選択。
    /// 候補なしなら null。
    /// </summary>
    public string? PickBestSsid(Guid adapterId, IEnumerable<string> availableSsids)
    {
        var p = Get(adapterId);
        if (!p.IsEnabled) return null;

        var available = new HashSet<string>(availableSsids);

        // 1. AutoConnectPriority (明示的に順位設定済み)
        foreach (var ssid in p.AutoConnectPriority)
            if (available.Contains(ssid)) return ssid;

        // 2. PinnedSsids (ピン留め順)
        foreach (var ssid in p.PinnedSsids)
            if (available.Contains(ssid)) return ssid;

        return null;
    }


    /// <summary>優先ネットワークリストに追加</summary>
    public void AddPreferred(Guid adapterId, string ssid)
    {
        var p = Get(adapterId);
        if (p.AutoConnectPriority.Contains(ssid)) return;
        var list = new List<string>(p.AutoConnectPriority) { ssid };
        Save(p with { AutoConnectPriority = list });
    }

    /// <summary>優先ネットワークリストから削除</summary>
    public void RemovePreferred(Guid adapterId, string ssid)
    {
        var p = Get(adapterId);
        Save(p with { AutoConnectPriority = p.AutoConnectPriority.Where(s => s != ssid).ToList() });
    }

    /// <summary>優先ネットワークの順位を上げる</summary>
    public void MoveUp(Guid adapterId, string ssid)
    {
        var p = Get(adapterId);
        var list = new List<string>(p.AutoConnectPriority);
        var idx = list.IndexOf(ssid);
        if (idx <= 0) return;
        (list[idx - 1], list[idx]) = (list[idx], list[idx - 1]);
        Save(p with { AutoConnectPriority = list });
    }

    /// <summary>優先ネットワーク一覧を取得</summary>
    public IReadOnlyList<string> GetPreferredNetworks(Guid adapterId)
        => Get(adapterId).AutoConnectPriority;

    /// <summary>
    /// 自動再接続の有効/無効を設定。
    /// <para>
    /// <paramref name="enabled"/> = false: 優先 SSID リスト両方をクリアする。
    /// 以後 <see cref="IsAutoReconnectEnabled"/> は false を返す(SSID が空のため)。
    /// </para>
    /// <para>
    /// <paramref name="enabled"/> = true: 意図的に何もしない。
    /// 自動再接続は SSID の明示登録(<see cref="PinSsid"/> / <see cref="AddPreferred"/>)によって
    /// 有効化するものであり、このメソッドで「スイッチを入れる」概念はない。
    /// </para>
    /// </summary>
    public void SetAutoReconnect(Guid adapterId, bool enabled)
    {
        if (!enabled)
        {
            var p = Get(adapterId);
            Save(p with
            {
                AutoConnectPriority = Array.Empty<string>(),
                PinnedSsids         = Array.Empty<string>()
            });
        }
        // enabled=true は意図的な no-op。上記 XML doc 参照。
    }

    private Dictionary<Guid, AdapterPreferences> Load()
    {
        if (!File.Exists(ConfigPath)) return new();
        try
        {
            var json = File.ReadAllText(ConfigPath);
            var sanitizedJson = SanitizePreferredBandNumbers(json, out var sanitizedPreferredBands);
            var list = JsonListLoadHelper.DeserializeEntries<AdapterPreferences>(sanitizedJson, out var skippedInvalid);
            if (list is null) return new();

            var result = new Dictionary<Guid, AdapterPreferences>();
            var skippedNulls = 0;
            var skippedDuplicates = 0;
            foreach (var prefs in list)
            {
                if (prefs is null)
                {
                    skippedNulls++;
                    continue;
                }
                var normalized = NormalizePreferences(prefs);
                if (!result.TryAdd(normalized.AdapterId, normalized))
                    skippedDuplicates++;
            }

            var skipped = skippedNulls + skippedDuplicates + skippedInvalid;
            if (skipped > 0)
            {
                _log.LogWarning(
                    "Skipped {SkippedCount} invalid adapter prefs entries in {Path}: {NullCount} null, {DuplicateCount} duplicate AdapterId, {InvalidCount} invalid",
                    skipped, ConfigPath, skippedNulls, skippedDuplicates, skippedInvalid);
            }
            if (sanitizedPreferredBands > 0)
            {
                _log.LogWarning(
                    "Reset {SanitizedCount} out-of-range PreferredBand values in {Path} to Any; the affected adapter entries were preserved",
                    sanitizedPreferredBands, ConfigPath);
            }
            return result;
        }
        catch (JsonException ex)
        {
            _log.LogWarning(ex, "Adapter prefs file corrupted, moved to {Path}.corrupt", ConfigPath);
            try { File.Move(ConfigPath, ConfigPath + ".corrupt", overwrite: true); }
            catch (IOException moveEx)             { _log.LogDebug(moveEx, "Could not move corrupted adapter prefs file to .corrupt"); }
            catch (UnauthorizedAccessException moveEx) { _log.LogDebug(moveEx, "Could not move corrupted adapter prefs file to .corrupt"); }
            return new();
        }
        catch (IOException ex) { _log.LogWarning(ex, "Failed to read adapter prefs {Path}", ConfigPath); return new(); }
        catch (UnauthorizedAccessException ex) { _log.LogWarning(ex, "Access denied reading adapter prefs {Path}", ConfigPath); return new(); }
    }

    private static AdapterPreferences NormalizePreferences(AdapterPreferences prefs)
        => prefs with
        {
            AutoConnectPriority = NormalizeSsidList(prefs.AutoConnectPriority),
            PinnedSsids = NormalizeSsidList(prefs.PinnedSsids),
            PreferredBand = Enum.IsDefined(prefs.PreferredBand) ? prefs.PreferredBand : BandPreference.Any
        };

    private static IReadOnlyList<string> NormalizeSsidList(IReadOnlyList<string?>? ssids)
    {
        if (ssids is null) return Array.Empty<string>();

        var normalized = new List<string>(ssids.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ssid in ssids)
        {
            if (string.IsNullOrEmpty(ssid) || !seen.Add(ssid)) continue;
            normalized.Add(ssid);
        }
        return normalized;
    }

    private static string SanitizePreferredBandNumbers(string json, out int sanitizedValueCount)
    {
        sanitizedValueCount = 0;
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array) return json;

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                {
                    element.WriteTo(writer);
                    continue;
                }

                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    if (property.NameEquals(nameof(AdapterPreferences.PreferredBand)) &&
                        property.Value.ValueKind == JsonValueKind.Number &&
                        !property.Value.TryGetInt32(out _))
                    {
                        writer.WriteNumberValue((int)BandPreference.Any);
                        sanitizedValueCount++;
                    }
                    else
                    {
                        property.Value.WriteTo(writer);
                    }
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // スナップショットをディスクへ書き込む。_lock の外で呼び、I/O 中に
    // 読み取りをブロックしない。_saveLock で書き込み同士のみ直列化する。
    private void Persist(List<AdapterPreferences> snapshot)
    {
        lock (_saveLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
                // 一時ファイル経由で原子的に置換し、書き込み中クラッシュでの破損を防ぐ。
                var tmp = ConfigPath + ".tmp";
                File.WriteAllText(tmp,
                    JsonSerializer.Serialize(snapshot, JsonWriteOptions));
                File.Move(tmp, ConfigPath, overwrite: true);
            }
            catch (IOException ex) { _log.LogWarning(ex, "Failed to save adapter prefs {Path}", ConfigPath); }
            catch (UnauthorizedAccessException ex) { _log.LogWarning(ex, "Access denied saving adapter prefs {Path}", ConfigPath); }
        }
    }
}

public sealed record AdapterPreferences
{
    public Guid              AdapterId { get; init; }
    /// <summary>ユーザー定義の表示名(例: "自宅用 USB ドングル")</summary>
    public string?           CustomLabel { get; init; }
    /// <summary>このアダプターを使用する</summary>
    public bool              IsEnabled { get; init; } = true;
    /// <summary>接続自動再接続のSSID優先順位</summary>
    public IReadOnlyList<string> AutoConnectPriority { get; init; } = Array.Empty<string>();
    /// <summary>ピン留めSSID(リスト先頭表示)</summary>
    public IReadOnlyList<string> PinnedSsids { get; init; } = Array.Empty<string>();
    /// <summary>このアダプターで使うバンド(例: 5GHz専用ドングル)</summary>
    public BandPreference    PreferredBand { get; init; } = BandPreference.Any;
    /// <summary>フェイルオーバー先アダプターID。このアダプターが切断時に自動切替 (null = 無効)</summary>
    public Guid?             FailoverAdapterId { get; init; }
    /// <summary>フェイルオーバー機能を有効にする</summary>
    public bool              EnableFailover { get; init; }
    /// <summary>ネットワーク一覧フィルタ: セキュアのみ表示</summary>
    public bool              ShowSecuredOnly { get; init; }
    /// <summary>ネットワーク一覧フィルタ: お気に入りを先頭表示</summary>
    public bool              ShowFavoritesFirst { get; init; } = true;
}

public enum BandPreference
{
    Any,        // 制限なし
    Only2_4GHz, // 2.4GHzのみ
    Only5GHz,   // 5GHzのみ
    Only6GHz    // 6GHzのみ (Wi-Fi 6E/7)
}
