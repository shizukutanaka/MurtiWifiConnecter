using System.Collections.Generic;

namespace MWC.Core.Models;

/// <summary>
/// スキャン結果と失敗分類。業務失敗を例外ではなく結果型で返す。
/// </summary>
public sealed record ScanOutcome(
    IReadOnlyList<WifiNetwork> Networks,
    ScanError Error);

/// <summary>スキャン失敗の分類。</summary>
public enum ScanError
{
    /// <summary>失敗なし。</summary>
    None,

    /// <summary>OS のプライバシー権限不足 (Windows 11 24H2+ の位置情報許可等)。</summary>
    PermissionDenied,

    /// <summary>権限以外のスキャン失敗。</summary>
    Failed
}
