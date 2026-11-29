using System;
using MWC.Core.Models;

namespace MWC.Core.Services;

/// <summary>
/// プラットフォーム例外をスキャン失敗分類へ対応付ける。
/// </summary>
public static class ScanErrorClassifier
{
    /// <summary>例外を利用者へ提示可能な失敗分類へ変換する。</summary>
    public static ScanError Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is UnauthorizedAccessException
            ? ScanError.PermissionDenied
            : ScanError.Failed;
    }
}
