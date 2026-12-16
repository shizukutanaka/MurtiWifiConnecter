using System;
using System.IO;
using FluentAssertions;
using MWC.Core.Models;
using MWC.Core.Services;
using Xunit;

namespace MWC.Core.Tests;

/// <summary>
/// NetworkHistoryService / EapAuthStatsService の永続化リストに null 要素が混入した場合の回帰テスト。
/// 実ユーザーの %LocalAppData% を触らないよう、テストごとに一時ファイルを注入する。
/// </summary>
public class PersistenceListLoadGuardTests
{
    [Fact]
    public void NetworkHistorySkipsNullEntryAndLoadsValidEntryWithoutThrowing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "history.json");
            File.WriteAllText(path, """
            [
              null,
              {
                "Ssid": "valid-history-ssid",
                "LastConnected": "2026-01-02T03:04:05+00:00",
                "ConnectCount": 3,
                "FailCount": 1
              }
            ]
            """);

            var svc = new NetworkHistoryService(historyPath: path);

            svc.Count.Should().Be(1);
            svc.GetRecentSsids().Should().Equal("valid-history-ssid");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void NetworkHistoryWithOnlyNullEntriesLoadsEmptyWithoutThrowing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "history.json");
            File.WriteAllText(path, "[null]");

            var svc = new NetworkHistoryService(historyPath: path);

            svc.Count.Should().Be(0);
            svc.GetRecentSsids().Should().BeEmpty();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void EapAuthStatsSkipsNullEntryAndLoadsValidEntryWithoutThrowing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "eap-stats.json");
            File.WriteAllText(path, """
            [
              null,
              {
                "Ssid": "valid-eap-ssid",
                "EapType": 13,
                "SuccessCount": 4,
                "FailCount": 2,
                "LastAttempt": "2026-01-02T03:04:05+00:00"
              }
            ]
            """);

            var svc = new EapAuthStatsService(statsPath: path);

            svc.GetAll().Should().HaveCount(1);
            var stat = svc.GetStat("valid-eap-ssid", EapType.EAP_TLS);
            stat.Should().NotBeNull();
            stat!.SuccessCount.Should().Be(4);
            stat.FailCount.Should().Be(2);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void EapAuthStatsWithOnlyNullEntriesLoadsEmptyWithoutThrowing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "eap-stats.json");
            File.WriteAllText(path, "[null]");

            var svc = new EapAuthStatsService(statsPath: path);

            svc.GetAll().Should().BeEmpty();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }


    [Fact]
    public void NetworkHistorySkipsOutOfRangeCountEntryAndLoadsValidEntry()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "history.json");
            File.WriteAllText(path, """
            [
              {
                "Ssid": "broken-history-ssid",
                "LastConnected": "2026-01-02T03:04:05+00:00",
                "ConnectCount": 1e999,
                "FailCount": 1
              },
              {
                "Ssid": "valid-history-ssid",
                "LastConnected": "2026-01-02T03:04:05+00:00",
                "ConnectCount": 3,
                "FailCount": 1
              }
            ]
            """);

            var svc = new NetworkHistoryService(historyPath: path);

            svc.Count.Should().Be(1);
            svc.GetRecentSsids().Should().Equal("valid-history-ssid");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void NetworkHistoryNegativeCountsNormalizeToZero()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "history.json");
            File.WriteAllText(path, """
            [
              {
                "Ssid": "negative-history-ssid",
                "LastConnected": "2026-01-02T03:04:05+00:00",
                "ConnectCount": -3,
                "FailCount": -1
              }
            ]
            """);

            var svc = new NetworkHistoryService(historyPath: path);

            var entry = svc.GetEntry("negative-history-ssid");
            entry.Should().NotBeNull();
            entry!.ConnectCount.Should().Be(0);
            entry.FailCount.Should().Be(0);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void NetworkHistoryCountAtIntMaxSaturatesInsteadOfOverflowing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "history.json");
            File.WriteAllText(path, """
            [
              {
                "Ssid": "saturated-history-ssid",
                "LastConnected": "2026-01-02T03:04:05+00:00",
                "ConnectCount": 2147483647,
                "FailCount": 0
              }
            ]
            """);

            var svc = new NetworkHistoryService(historyPath: path);
            svc.RecordConnection("saturated-history-ssid", success: true);

            svc.GetEntry("saturated-history-ssid")!.ConnectCount.Should().Be(int.MaxValue);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void EapAuthStatsSkipsOutOfRangeCountEntryAndLoadsValidEntry()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "eap-stats.json");
            File.WriteAllText(path, """
            [
              {
                "Ssid": "broken-eap-ssid",
                "EapType": 13,
                "SuccessCount": 1e999,
                "FailCount": 2,
                "LastAttempt": "2026-01-02T03:04:05+00:00"
              },
              {
                "Ssid": "valid-eap-ssid",
                "EapType": 13,
                "SuccessCount": 4,
                "FailCount": 2,
                "LastAttempt": "2026-01-02T03:04:05+00:00"
              }
            ]
            """);

            var svc = new EapAuthStatsService(statsPath: path);

            svc.GetAll().Should().HaveCount(1);
            svc.GetStat("valid-eap-ssid", EapType.EAP_TLS)!.SuccessCount.Should().Be(4);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void EapAuthStatsSkipsOutOfRangeEapTypeEntryAndLoadsValidEntry()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "eap-stats.json");
            File.WriteAllText(path, """
            [
              {
                "Ssid": "broken-eap-type-ssid",
                "EapType": 1e999,
                "SuccessCount": 4,
                "FailCount": 2,
                "LastAttempt": "2026-01-02T03:04:05+00:00"
              },
              {
                "Ssid": "valid-eap-ssid",
                "EapType": 13,
                "SuccessCount": 4,
                "FailCount": 2,
                "LastAttempt": "2026-01-02T03:04:05+00:00"
              }
            ]
            """);

            var svc = new EapAuthStatsService(statsPath: path);

            svc.GetAll().Should().HaveCount(1);
            svc.GetStat("valid-eap-ssid", EapType.EAP_TLS).Should().NotBeNull();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void EapAuthStatsNegativeCountsNormalizeToZero()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "eap-stats.json");
            File.WriteAllText(path, """
            [
              {
                "Ssid": "negative-eap-ssid",
                "EapType": 13,
                "SuccessCount": -4,
                "FailCount": -2,
                "LastAttempt": "2026-01-02T03:04:05+00:00"
              }
            ]
            """);

            var svc = new EapAuthStatsService(statsPath: path);

            var stat = svc.GetStat("negative-eap-ssid", EapType.EAP_TLS);
            stat.Should().NotBeNull();
            stat!.SuccessCount.Should().Be(0);
            stat.FailCount.Should().Be(0);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void EapAuthStatsSkipsUnknownEapTypeAndLoadsValidEntry()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "eap-stats.json");
            File.WriteAllText(path, """
            [
              {
                "Ssid": "unknown-eap-type-ssid",
                "EapType": 999,
                "SuccessCount": 4,
                "FailCount": 2,
                "LastAttempt": "2026-01-02T03:04:05+00:00"
              },
              {
                "Ssid": "valid-eap-ssid",
                "EapType": 13,
                "SuccessCount": 4,
                "FailCount": 2,
                "LastAttempt": "2026-01-02T03:04:05+00:00"
              }
            ]
            """);

            var svc = new EapAuthStatsService(statsPath: path);

            svc.GetAll().Should().HaveCount(1);
            svc.GetStat("valid-eap-ssid", EapType.EAP_TLS).Should().NotBeNull();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void EapAuthStatsCountAtIntMaxSaturatesInsteadOfOverflowing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "eap-stats.json");
            File.WriteAllText(path, """
            [
              {
                "Ssid": "saturated-eap-ssid",
                "EapType": 13,
                "SuccessCount": 2147483647,
                "FailCount": 0,
                "LastAttempt": "2026-01-02T03:04:05+00:00"
              }
            ]
            """);

            var svc = new EapAuthStatsService(statsPath: path);
            svc.RecordAttempt("saturated-eap-ssid", EapType.EAP_TLS, success: true);

            svc.GetStat("saturated-eap-ssid", EapType.EAP_TLS)!.SuccessCount.Should().Be(int.MaxValue);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }


    [Fact]
    public void NetworkStatsSummarySaturatesAggregateCountsInsteadOfOverflowing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "history.json");
            var now = DateTimeOffset.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
            File.WriteAllText(path, $$"""
            [
              { "Ssid": "max-a", "LastConnected": "{{now}}", "ConnectCount": 2147483647, "FailCount": 0 },
              { "Ssid": "max-b", "LastConnected": "{{now}}", "ConnectCount": 2147483647, "FailCount": 0 }
            ]
            """);

            var svc = new NetworkHistoryService(historyPath: path);
            var stats = svc.GetStats(days: 1);

            stats.TotalConnects.Should().Be(int.MaxValue);
            stats.SuccessRate.Should().Be(1.0);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void EapAuthStatTotalAttemptsSaturatesInsteadOfOverflowing()
    {
        var stat = new EapAuthStat(
            "saturated-total", EapType.EAP_TLS, int.MaxValue, 1, DateTimeOffset.UtcNow);

        stat.TotalAttempts.Should().Be(int.MaxValue);
        stat.SuccessRate.Should().BeLessThan(1.0);
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mwc-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
