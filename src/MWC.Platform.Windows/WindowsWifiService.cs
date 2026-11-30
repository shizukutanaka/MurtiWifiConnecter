using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ManagedNativeWifi;
using Microsoft.Extensions.Logging;
using MWC.Core.Abstractions;
using MWC.Core.Models;
using MWC.Core.Services;

// MWC.Core.Models にも PhyType がある(WifiNetwork の公開型)ため、
// ManagedNativeWifi 側は別名で参照する。`using` エイリアスはファイル単位で
// 有効(名前空間やクラスをまたいで共有できない)ため、この別名を使う
// メソッドは全て本ファイル内にある必要がある — 2026-09 に気づいた実際の欠陥として、
// 以前はこの別名を定義せずに `PhyType_` を参照しており、単体では一度もコンパイル
// できていなかった(NetworkStateChangedEventHandlerBridge.cs 側の別名は別ファイルの
// ものであり効かない)。
using PhyType_ = ManagedNativeWifi.PhyType;

namespace MWC.Platform.Windows;

/// <summary>
/// ManagedNativeWifi 3.x を使った IWifiService 実装。
/// netsh.exe / WMI を一切使わず WlanAPI 直叩き。
/// API バージョン差異は try/catch で吸収。
/// </summary>
public sealed class WindowsWifiService : IWifiService
{
    private readonly ILogger<WindowsWifiService> _log;
    private readonly IConnectivityChecker        _connectivity;
    private readonly IBeaconIeProvider           _ieProvider;
    private readonly BeaconEnrichmentService     _enrichment = new();

    public WindowsWifiService(
        ILogger<WindowsWifiService> log,
        IConnectivityChecker connectivity,
        IBeaconIeProvider? ieProvider = null)
    {
        _log          = log;
        _connectivity = connectivity;
        // 生 IE 供給源が無ければ Null オブジェクト (基本スキャンのみ、劣化なし)
        _ieProvider   = ieProvider ?? NullBeaconIeProvider.Instance;
    }

    // ── Adapters ────────────────────────────────────────────────────
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "IWifiService boundary: adapter enumeration degrades to an empty list when the WLAN stack is unavailable; ManagedNativeWifi surfaces native failures as undocumented exception types.")]
    public Task<IReadOnlyList<WifiAdapter>> GetAdaptersAsync(CancellationToken ct = default)
    {
        try
        {
            var list = NativeWifi.EnumerateInterfaces()
                .Select(i => new WifiAdapter
                {
                    Id            = i.Id,
                    Name          = i.Description ?? i.Id.ToString(),
                    Description   = i.Description ?? "",
                    State         = MapState(i.State),
                    // ConnectedSsid must be set here; AdapterFailoverService reads it
                    // to detect link-loss transitions. Without this, currentSsid is
                    // always null and the failover trigger never fires.
                    ConnectedSsid = GetConnectedSsid(i.Id)
                })
                .ToList();
            return Task.FromResult<IReadOnlyList<WifiAdapter>>(list);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "EnumerateInterfaces failed");
            return Task.FromResult<IReadOnlyList<WifiAdapter>>(Array.Empty<WifiAdapter>());
        }
    }

    // ── Scan ─────────────────────────────────────────────────────────
    /// <summary>
    /// 利用可能なネットワークをスキャンする。
    /// 注意: Windows 11 24H2 以降は Wi-Fi スキャン / SSID 列挙に「位置情報」プライバシー
    /// 許可が必要。未許可だと Native Wifi が <see cref="UnauthorizedAccessException"/> を
    /// 投げ、列挙結果が空になる。本実装はこれを区別して実用的な案内をログに出す。
    /// </summary>
    public async Task<IReadOnlyList<WifiNetwork>> ScanAsync(
        Guid adapterId, CancellationToken ct = default)
    {
        var outcome = await ScanWithStatusAsync(adapterId, ct);
        return outcome.Networks;
    }

    /// <summary>
    /// スキャン結果に失敗分類を付けて返す。Windows 11 24H2+ で位置情報許可が
    /// 無い場合の空結果を「0件の成功」と区別する。
    /// </summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Scan is best-effort by design: the trigger call, BSS/IE enrichment and enumeration each degrade to partial or empty results instead of throwing (see the class doc: API differences are absorbed by try/catch). Failures are surfaced through ScanOutcome.")]
    public async Task<ScanOutcome> ScanWithStatusAsync(
        Guid adapterId, CancellationToken ct = default)
    {
        var scanError = ScanError.None;
        try
        {
            // 実 API に (Guid, TimeSpan, CancellationToken) のオーバーロードは無い
            // (3.0.2 実物で確認)。アダプターを指定する形は
            // (ScanMode, IEnumerable<Guid>, TimeSpan, CancellationToken) を使う。
            // interfaceIds は ScanMode.OnlySpecified の時だけ効く。
            var scanTimeout = TimeSpan.FromSeconds(8);
            var scannedIds = await NativeWifi.ScanNetworksAsync(
                ScanMode.OnlySpecified, new[] { adapterId }, scanTimeout, ct);
            ct.ThrowIfCancellationRequested();
            if (!scannedIds.Contains(adapterId))
            {
                // ManagedNativeWifi は scan_fail / timeout を例外ではなく
                // 「成功した interface ID の一覧からの欠落」として返す。
                _log.LogWarning("Wi-Fi scan did not complete for adapter {AdapterId} within {Timeout}", adapterId, scanTimeout);
                scanError = ScanError.Failed;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException ex)
        {
            _log.LogWarning(ex, "Wi-Fi scan denied — grant Location permission in " +
                "Windows Settings > Privacy & security > Location (required on Windows 11 24H2+).");
            scanError = ScanErrorClassifier.Classify(ex);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "ScanNetworks warning");
            scanError = ScanErrorClassifier.Classify(ex);
        }

        try
        {
            // BSS 情報(BSSID/RSSI/Channel)を取得
            var bssMap = BuildBssMap(adapterId);

            // 既知の制限: SSID は仕様上 UTF-8 が保証されず、日本では Shift-JIS(cp932)で
            // 設定された AP が存在する。ManagedNativeWifi の Ssid.ToString() は UTF-8 として
            // 解釈するため、非 UTF-8 SSID は文字化けしうる。厳密対応には Ssid.ToBytes() を
            // 取得し UTF-8 検証 → 失敗時 cp932 フォールバック(System.Text.Encoding.CodePages)
            // が必要。実機(Windows)での検証が要るため将来対応とする。
            var networks = NativeWifi.EnumerateAvailableNetworks()
                .Where(n => n.InterfaceInfo.Id == adapterId)
                .GroupBy(n => n.Ssid.ToString())
                .Where(g => !string.IsNullOrWhiteSpace(g.Key))
                .Select(g =>
                {
                    var first = g.First();
                    var ssid  = g.Key;
                    var bssList = bssMap.TryGetValue(ssid, out var bl) ? bl
                                : Array.Empty<BssInfo>();
                    int ch  = bssList.Length > 0 ? bssList[0].Channel  : 0;
                    int rssi = bssList.Length > 0 ? bssList[0].Rssi    : 0;
                    int freq = bssList.Length > 0 ? bssList[0].FrequencyMhz : 0;
                    var phy  = bssList.Length > 0 ? bssList[0].Phy     : MWC.Core.Models.PhyType.Unknown;

                    return new WifiNetwork
                    {
                        Ssid         = ssid,
                        BssEntries   = bssList,
                        SignalQuality = (int)first.SignalQuality,
                        Rssi         = rssi != 0 ? rssi : null,
                        Auth         = first.CipherAlgorithm is CipherAlgorithm.WEP
                                       ? AuthMethod.WEP
                                       : MapAuth(first.AuthenticationAlgorithm),
                        Cipher       = MapCipher(first.CipherAlgorithm),
                        Band         = FreqToBand(freq > 0 ? freq : ChannelToFreq(ch)),
                        Channel      = ch,
                        Phy          = phy,
                        FrequencyMhz = freq > 0 ? freq : null,
                        HasProfile   = !string.IsNullOrEmpty(first.ProfileName),
                        ProfileName  = string.IsNullOrEmpty(first.ProfileName)
                                       ? null : first.ProfileName,
                    };
                })
                .OrderByDescending(n => n.IsConnected)
                .ThenByDescending(n => n.SignalQuality)
                .ToList();

            // 接続中 SSID をマーク
            string? conn = GetConnectedSsid(adapterId);
            var marked = networks
                .Select(n => n with { IsConnected = n.Ssid == conn })
                .ToList();

            // 生 IE が供給される環境では詳細解析で強化 (Country/TPC/BSS Load/FT/MDID 等)。
            // 供給源が無い (Null プロバイダ) 場合は marked をそのまま返す。
            try
            {
                var rawBeacons = _ieProvider.GetRawBeacons(adapterId);
                return new ScanOutcome(_enrichment.Enrich(marked, rawBeacons), scanError);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Beacon IE enrichment skipped");
                return new ScanOutcome(marked, scanError);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException ex)
        {
            // Windows 11 24H2+ gates network enumeration behind the Location
            // privacy permission. Surface this distinctly so an empty scan is
            // diagnosable rather than reported as a generic failure.
            _log.LogWarning(ex, "Wi-Fi network enumeration denied — grant Location permission in " +
                "Windows Settings > Privacy & security > Location (required on Windows 11 24H2+).");
            return new ScanOutcome(Array.Empty<WifiNetwork>(), ScanErrorClassifier.Classify(ex));
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "EnumerateAvailableNetworks failed");
            return new ScanOutcome(Array.Empty<WifiNetwork>(), ScanErrorClassifier.Classify(ex));
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Best-effort enrichment: any failure returns the partial map built so far; scan results must not be lost because BSS detail collection failed.")]
    private Dictionary<string, BssInfo[]> BuildBssMap(Guid adapterId)
    {
        var map = new Dictionary<string, List<BssInfo>>(StringComparer.Ordinal);
        try
        {
            foreach (var bss in NativeWifi.EnumerateBssNetworks()
                         .Where(b => b.InterfaceInfo.Id == adapterId))
            {
                var ssid = bss.Ssid.ToString();
                if (string.IsNullOrWhiteSpace(ssid)) continue;

                if (!map.TryGetValue(ssid, out var list))
                    map[ssid] = list = new();

                // 実 API の `BssNetworkInfo.Frequency` は中心周波数(KHz)。
                // 2026-09 修正: 以前は `bss.Band`(GHz 帯域を示すだけの float。
                // Nullable でもない)を KHz 値のように扱っており存在しないメンバー
                // `.HasValue` 経由でコンパイルすら通っていなかった。
                int freqMhz = bss.Frequency > 0
                    ? bss.Frequency / 1000
                    : ChannelToFreq(bss.Channel);

                list.Add(new BssInfo
                {
                    Bssid        = bss.Bssid.ToString(),
                    Rssi         = bss.Rssi,
                    Channel      = bss.Channel,
                    FrequencyMhz = freqMhz,
                    Phy          = MapPhy(bss.PhyType),
                    // ManagedNativeWifi 3.0.2 はチャネル幅を一切公開していない
                    // (`ChannelBandwidth` という型自体が実ソースに存在しない —
                    // 2026-09 に実ソースを直接確認。以前の `bss.Bandwidth` 参照は
                    // 存在しないメンバーで、これもコンパイルできていなかった)。
                    // 取得手段が無い以上 0(不明)を返すのが正直な実装。
                    ChannelWidth = 0,
                });
            }
        }
        catch (Exception ex) { _log.LogDebug(ex, "EnumerateBssNetworks skipped"); }

        return map.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
    }

    // ── Profile ──────────────────────────────────────────────────────
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Boolean result API: any failure is reported as false, never thrown across the IWifiService boundary.")]
    public Task<bool> RegisterProfileAsync(Guid adapterId, string profileXml,
        bool overwrite, CancellationToken ct = default)
    {
        try
        {
            // profileSecurity は all-user プロファイルの SDDL セキュリティ記述子
            // (省略可能。ネイティブ WlanSetProfile は NULL を許容する)。
            // ライブラリのシグネチャに `?` は無いが、既定のセキュリティ設定を使う
            // 意図で null を渡す。
            return Task.FromResult(
                NativeWifi.SetProfile(adapterId, ProfileType.AllUser,
                    profileXml, null!, overwrite));
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "SetProfile failed");
            return Task.FromResult(false);
        }
    }

    /// <summary>
    /// 登録済み 802.1X プロファイルへ EAP ユーザー資格情報 XML を紐づける。
    /// Win32 <c>wlanapi.dll</c> の <c>WlanSetProfileEapXmlUserData</c> を直接呼び出す
    /// (<c>WlanSetProfileEapUserData</c> は生バイナリ BLOB 専用であり、XML 文字列は
    /// <c>WlanSetProfileEapXmlUserData</c> が受理する)。
    /// パスワードを含む XML はログや例外メッセージへ一切出力しない。
    /// </summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Result-type API: unexpected native/interop failures are mapped to EapUserDataResult.Fail(OsError) without exposing credential XML.")]
    public Task<EapUserDataResult> SetProfileEapUserDataAsync(
        Guid adapterId, string profileName, string eapUserDataXml,
        CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled<EapUserDataResult>(ct);

        if (string.IsNullOrEmpty(profileName) || string.IsNullOrEmpty(eapUserDataXml))
            return Task.FromResult(EapUserDataResult.Fail(ConnectionFailure.InvalidProfile));

        IntPtr clientHandle = IntPtr.Zero;
        try
        {
            int openRet = WlanOpenHandle(WLAN_CLIENT_VERSION, IntPtr.Zero, out _, out clientHandle);
            if (openRet != ERROR_SUCCESS)
            {
                _log.LogError(
                    "WlanOpenHandle failed while setting EAP user data for adapter {AdapterId}: Win32 error {ErrorCode}",
                    adapterId, openRet);
                return Task.FromResult(EapUserDataResult.Fail(MapWlanEapUserDataError(openRet)));
            }

            // dwFlags = 0: 呼び出し元ユーザー単位で資格情報を登録する (AllUsers は管理者権限が必要)。
            int setRet = WlanSetProfileEapXmlUserData(
                clientHandle,
                ref adapterId,
                profileName,
                WLAN_SET_EAPHOST_DATA_CURRENT_USER,
                eapUserDataXml,
                IntPtr.Zero);

            if (setRet != ERROR_SUCCESS)
            {
                _log.LogError(
                    "WlanSetProfileEapXmlUserData failed for adapter {AdapterId} profileHash={ProfileHash}: Win32 error {ErrorCode}",
                    adapterId, MwcLog.HashSsid(profileName), setRet);
                return Task.FromResult(EapUserDataResult.Fail(MapWlanEapUserDataError(setRet)));
            }

            return Task.FromResult(EapUserDataResult.Ok);
        }
        catch (UnauthorizedAccessException)
        {
            _log.LogError(
                "SetProfileEapUserDataAsync denied for adapter {AdapterId} profileHash={ProfileHash}",
                adapterId, MwcLog.HashSsid(profileName));
            return Task.FromResult(EapUserDataResult.Fail(ConnectionFailure.InsufficientPrivilege));
        }
        catch (Exception ex)
        {
            _log.LogError(
                "SetProfileEapUserDataAsync failed for adapter {AdapterId} profileHash={ProfileHash} ({ExceptionType})",
                adapterId, MwcLog.HashSsid(profileName), ex.GetType().Name);
            return Task.FromResult(EapUserDataResult.Fail(ConnectionFailure.OsError));
        }
        finally
        {
            if (clientHandle != IntPtr.Zero)
            {
                int closeRet = WlanCloseHandle(clientHandle, IntPtr.Zero);
                if (closeRet != ERROR_SUCCESS)
                    _log.LogDebug("WlanCloseHandle failed with error {ErrorCode}", closeRet);
            }
        }
    }

    // ── Connect ──────────────────────────────────────────────────────
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Result-type API: unexpected failures are mapped to ConnectionFailure.OsError so callers always get a structured outcome.")]
    public async Task<ConnectionResult> ConnectAsync(
        Guid adapterId, string profileName, string ssid,
        TimeSpan timeout, CancellationToken ct = default)
    {
        try
        {
            using var waiter = new ConnectionWaiter(adapterId, _log);
            bool req = NativeWifi.ConnectNetwork(adapterId, profileName, BssType.Any);
            if (!req) return ConnectionResult.Fail(ConnectionFailure.ProfileRejected);

            var outcome = await waiter.WaitAsync(timeout, ct);
            if (outcome != ConnectionOutcome.Connected)
                return ConnectionResult.Fail(outcome switch
                {
                    ConnectionOutcome.BadCredentials => ConnectionFailure.BadCredentials,
                    ConnectionOutcome.NotInRange     => ConnectionFailure.NotInRange,
                    ConnectionOutcome.Timeout        => ConnectionFailure.Timeout,
                    ConnectionOutcome.Cancelled      => ConnectionFailure.Cancelled,
                    _ => ConnectionFailure.Unknown
                });

            // 疎通確認は「今接続したこのアダプター」に束縛して行う。既定ルートが
            // 別アダプター(有線/別 Wi-Fi)の場合、束縛しないとそちらの疎通を誤報告する。
            var conn = await _connectivity.CheckAsync(adapterId, ct);
            return ConnectionResult.Ok(ssid, conn.HasInternet, conn.CaptivePortalDetected);
        }
        catch (OperationCanceledException)
            { return ConnectionResult.Fail(ConnectionFailure.Cancelled); }
        catch (UnauthorizedAccessException)
            { return ConnectionResult.Fail(ConnectionFailure.InsufficientPrivilege); }
        catch (Exception ex)
        {
            _log.LogError(ex, "ConnectAsync failed for {Ssid}", PiiMask.Ssid(ssid));
            return ConnectionResult.Fail(ConnectionFailure.OsError);
        }
    }

    // ── Misc ─────────────────────────────────────────────────────────
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Boolean result API: any failure is reported as false, never thrown across the IWifiService boundary.")]
    public Task<bool> DisconnectAsync(Guid adapterId, CancellationToken ct = default)
    {
        try   { return Task.FromResult(NativeWifi.DisconnectNetwork(adapterId)); }
        catch (Exception ex)
        {
            _log.LogError(ex, "DisconnectAsync failed for adapter {Id}", adapterId);
            return Task.FromResult(false);
        }
    }

    public Task<bool> DeleteProfileAsync(Guid adapterId, string profileName,
        CancellationToken ct = default)
        => Task.FromResult(NativeWifi.DeleteProfile(adapterId, profileName));

    public Task<IReadOnlyList<string>> ListProfilesAsync(Guid adapterId,
        CancellationToken ct = default)
    {
        var list = NativeWifi.EnumerateProfiles()
            .Where(p => p.InterfaceInfo.Id == adapterId)
            .Select(p => p.Name).ToList();
        return Task.FromResult<IReadOnlyList<string>>(list);
    }

    // ── Events ───────────────────────────────────────────────────────
    public async IAsyncEnumerable<WifiEvent> SubscribeEventsAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var ch = Channel.CreateUnbounded<WifiEvent>();

        void OnChanged(object? s, NetworkStateChangedEventArgs e)
        {
            // 2026-09 修正: `NetworkStateChangedEventArgs`(ConnectionWaiter.cs で定義)は
            // InterfaceId/State/Reason/ConnectionMode のみを持ち、`Ssid` は存在しない
            // (以前の参照は一度もコンパイルできていなかった)。
            // 2026-11-16: Bridge が実 API (NativeWifiPlayer.ConnectionChanged)への
            // 対応付けを実装した。ただし自製型に Ssid の置き場が無いのは変わらない
            // ため、ここでは引き続き null を渡す (Ssid が要るなら型の拡張が別途必要)。
            ch.Writer.TryWrite(new WifiEvent(
                e.InterfaceId,
                MapEventType(e.State),
                null,
                DateTimeOffset.UtcNow));
        }

        // 接続状態の変化は Bridge 経由で購読する (実 API との対応付けは
        // Bridge 側に一本化。Player が使えない環境ではイベントが来ないだけ)。
        NetworkStateChangedEventHandlerBridge.Subscribe(OnChanged, _log);
        try
        {
            await foreach (var ev in ch.Reader.ReadAllAsync(ct))
                yield return ev;
        }
        finally
        {
            NetworkStateChangedEventHandlerBridge.Unsubscribe(OnChanged);
            ch.Writer.TryComplete();
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────
    // 2026-09 修正: `NativeWifi.EnumerateConnectedNetworks()` は ManagedNativeWifi 3.0.2
    // (github.com/emoacht/ManagedNativeWifi, Source/ManagedNativeWifi/NativeWifi.cs で実ソース確認)
    // に**存在しない**メソッドだった — この呼び出しは一度もコンパイルされたことがなく、
    // `WindowsWifiService.cs` 全体が NuGet 未取得のため型検査対象外だったため誰も気づけなかった。
    // 正しい実 API は `GetCurrentConnection(Guid interfaceId)` で、アダプター単位で直接引ける
    // (`CurrentConnectionInfo.Ssid` は同じ `NetworkIdentifier` 型 — 元コードの `.ToString()` は
    // そのまま使える)。
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Best-effort query: any failure is indistinguishable from 'not connected' for callers and is reported as null.")]
    private string? GetConnectedSsid(Guid adapterId)
    {
        try
        {
            var (result, info) = NativeWifi.GetCurrentConnection(adapterId);
            return result == ActionResult.Success ? info.Ssid.ToString() : null;
        }
        catch (Exception ex) { _log.LogDebug(ex, "GetConnectedSsid failed for adapter {Id}", adapterId); return null; }
    }

    private static AdapterState MapState(InterfaceState s) => s switch
    {
        InterfaceState.Connected     => AdapterState.Connected,
        InterfaceState.Disconnecting => AdapterState.Disconnecting,
        InterfaceState.Disconnected  => AdapterState.Disconnected,
        InterfaceState.Associating   => AdapterState.Associating,
        InterfaceState.Discovering   => AdapterState.Discovering,
        InterfaceState.Authenticating=> AdapterState.Authenticating,
        _                            => AdapterState.NotReady,
    };

    // 2026-09 修正: 実 API の型名は `AuthenticationAlgorithm`(`AuthAlgorithm` は
    // 実在しない)。メンバー名も .NET 風 PascalCase (`RsnaPsk` 等) ではなく、ネイティブ
    // DOT11 定数に合わせた表記 (`RSNA_PSK` 等)。以前の版はどちらも誤っており、
    // このメソッド全体が一度もコンパイルされていなかった。
    private static AuthMethod MapAuth(AuthenticationAlgorithm a) => a switch
    {
        AuthenticationAlgorithm.Open         => AuthMethod.Open,
        AuthenticationAlgorithm.RSNA_PSK     => AuthMethod.WPA2PSK,
        AuthenticationAlgorithm.WPA_PSK      => AuthMethod.WPAPSK,
        AuthenticationAlgorithm.RSNA         => AuthMethod.WPA2Enterprise,
        AuthenticationAlgorithm.WPA          => AuthMethod.WPA2Enterprise,
        AuthenticationAlgorithm.WPA3_SAE     => AuthMethod.WPA3SAE,
        AuthenticationAlgorithm.OWE          => AuthMethod.OWE,
        AuthenticationAlgorithm.WPA3_ENT_192 => AuthMethod.WPA3Enterprise192,
        _ => AuthMethod.Open,
    };

    // 2026-09 修正: メンバー名が .NET 風 PascalCase (`Ccmp` 等) ではなく
    // ネイティブ DOT11 定数由来の表記 (`CCMP` 等)。C# の enum メンバーは
    // 大文字小文字を区別するため、以前の版は 1 つも一致せずコンパイル不能だった。
    private static CipherType MapCipher(CipherAlgorithm c) => c switch
    {
        CipherAlgorithm.CCMP     => CipherType.AES,
        CipherAlgorithm.TKIP     => CipherType.TKIP,
        CipherAlgorithm.WEP      => CipherType.WEP,
        CipherAlgorithm.GCMP_256 => CipherType.GCMP256,
        CipherAlgorithm.None     => CipherType.None,
        _ => CipherType.AES,
    };

    // 2026-09 修正: `PhyType_.B/.A/.G/.N/.Ac/.Ax/.Be` は実ソースのどこにも存在しない
    // (実際の命名は下記の Ofdm/HrDsss 等。ManagedNativeWifi 自身が
    // `PhyTypeExtension.ToProtocolName()` で同じ対応表を公開している)。
    private static MWC.Core.Models.PhyType MapPhy(PhyType_ p) => p switch
    {
        PhyType_.HrDsss => MWC.Core.Models.PhyType.Dot11b,
        PhyType_.Ofdm   => MWC.Core.Models.PhyType.Dot11a,
        PhyType_.Erp    => MWC.Core.Models.PhyType.Dot11g,
        PhyType_.Ht     => MWC.Core.Models.PhyType.Dot11n,
        PhyType_.Vht    => MWC.Core.Models.PhyType.Dot11ac,
        PhyType_.He     => MWC.Core.Models.PhyType.Dot11ax,
        PhyType_.Eht    => MWC.Core.Models.PhyType.Dot11be,
        _ => MWC.Core.Models.PhyType.Unknown,
    };

    private static WifiBand FreqToBand(int mhz) =>
        mhz >= 5925 ? WifiBand.Band6GHz :
        mhz >= 5000 ? WifiBand.Band5GHz :
        mhz >= 2400 ? WifiBand.Band2_4GHz :
        WifiBand.Unknown;

    /// <summary>
    /// チャンネル番号から中心周波数(MHz)を推定する **フォールバック**。
    /// ドライバーが実周波数を報告した場合は常にそちらを優先する(呼び出し側参照)。
    /// 注意: 6GHz(802.11ax 6E)はチャンネル番号 1〜233 を再利用するため、
    /// 2.4GHz(1〜14)/5GHz(32〜177)と数値が重複し、チャンネル番号のみでは
    /// バンドを一意に判別できない。ここでは普及度の高い 2.4GHz / 5GHz を優先し、
    /// どの帯域とも重複しない 178〜233 のみ 6GHz と確定する。
    /// 15〜31 のような無効チャンネルは 0(不明)を返す。
    /// </summary>
    private static int ChannelToFreq(int ch)
    {
        if (ch == 14)               return 2484;                 // 2.4GHz ch14 (日本)
        if (ch >= 1   && ch <= 13)  return 2412 + (ch - 1) * 5;  // 2.4GHz
        if (ch >= 32  && ch <= 177) return 5000 + ch * 5;        // 5GHz UNII
        if (ch >= 178 && ch <= 233) return 5950 + ch * 5;        // 6GHz 6E (非重複域のみ)
        return 0;                                                // 不明 / 無効チャンネル
    }

    private static WifiEventType MapEventType(string? s) => (s ?? "").ToLowerInvariant() switch
    {
        "connected"    => WifiEventType.Connected,
        "disconnected" => WifiEventType.Disconnected,
        "associating"  => WifiEventType.Connecting,
        "discovering"  => WifiEventType.Connecting,
        _              => WifiEventType.ScanComplete,
    };

    private static ConnectionFailure MapWlanEapUserDataError(int win32Error) => win32Error switch
    {
        ERROR_ACCESS_DENIED     => ConnectionFailure.InsufficientPrivilege,
        ERROR_BAD_PROFILE       => ConnectionFailure.InvalidProfile,
        ERROR_INVALID_PARAMETER => ConnectionFailure.InvalidProfile,
        ERROR_NOT_FOUND         => ConnectionFailure.ProfileRejected,
        ERROR_NOT_SUPPORTED     => ConnectionFailure.ProfileRejected,
        _                       => ConnectionFailure.OsError,
    };

    // ── WLAN EAP User Data P/Invoke ──────────────────────────────────
    private const uint WLAN_CLIENT_VERSION                = 2;
    private const uint WLAN_SET_EAPHOST_DATA_CURRENT_USER = 0;

    private const int ERROR_SUCCESS           = 0;
    private const int ERROR_ACCESS_DENIED     = 5;
    private const int ERROR_NOT_SUPPORTED     = 50;
    private const int ERROR_INVALID_PARAMETER = 87;
    private const int ERROR_NOT_FOUND         = 1168;
    private const int ERROR_BAD_PROFILE       = 1206;

    [DllImport("wlanapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WlanOpenHandle(
        uint dwClientVersion,
        IntPtr pReserved,
        out uint pdwNegotiatedVersion,
        out IntPtr phClientHandle);

    [DllImport("wlanapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WlanCloseHandle(
        IntPtr hClientHandle,
        IntPtr pReserved);

    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WlanSetProfileEapXmlUserData(
        IntPtr hClientHandle,
        ref Guid pInterfaceGuid,
        [MarshalAs(UnmanagedType.LPWStr)] string strProfileName,
        uint dwFlags,
        [MarshalAs(UnmanagedType.LPWStr)] string strEapXmlUserData,
        IntPtr pReserved);
}
