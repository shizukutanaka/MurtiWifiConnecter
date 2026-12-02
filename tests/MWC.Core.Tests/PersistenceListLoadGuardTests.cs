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

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mwc-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
