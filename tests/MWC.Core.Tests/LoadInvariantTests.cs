using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using MWC.Core.Models;
using MWC.Core.Services;
using Xunit;

namespace MWC.Core.Tests;

/// <summary>
/// NetworkHistoryService / EapAuthStatsService の Load が、書き込み側が維持する
/// 不変条件 (キー一意性と件数上限) を壊れた永続化ファイルにも復元する回帰テスト。
/// 実ユーザーの %LocalAppData% を触らないよう、テストごとに一時ファイルを注入する。
/// </summary>
public class LoadInvariantTests
{
    private static readonly DateTimeOffset Timestamp = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    [Fact]
    public void NetworkHistoryLoadRemovesDuplicateSsidKeepingFirstEntry()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "history.json");
            File.WriteAllText(path, """
            [
              {
                "Ssid": "duplicate-history-ssid",
                "LastConnected": "2026-01-02T03:04:05+00:00",
                "ConnectCount": 7,
                "FailCount": 2
              },
              {
                "Ssid": "duplicate-history-ssid",
                "LastConnected": "2026-01-01T03:04:05+00:00",
                "ConnectCount": 99,
                "FailCount": 88
              }
            ]
            """);

            var svc = new NetworkHistoryService(historyPath: path);

            svc.Count.Should().Be(1);
            var entry = svc.GetEntry("duplicate-history-ssid");
            entry.Should().NotBeNull();
            entry!.ConnectCount.Should().Be(7);
            entry.FailCount.Should().Be(2);
            entry.LastConnected.Should().Be(Timestamp);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void NetworkHistoryLoadTruncatesEntriesBeyondMaxEntriesKeepingFileOrder()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "history.json");
            var entries = Enumerable.Range(0, 501)
                .Select(i => new ConnectionHistoryEntry($"history-{i:000}", Timestamp, 1, 0));
            File.WriteAllText(path, JsonSerializer.Serialize(entries));

            var svc = new NetworkHistoryService(historyPath: path);

            svc.Count.Should().Be(500);
            svc.GetAll().Select(e => e.Ssid).Should().Equal(
                Enumerable.Range(0, 500).Select(i => $"history-{i:000}"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void EapAuthStatsLoadRemovesDuplicateSsidAndEapTypeKeepingFirstEntry()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "eap-stats.json");
            File.WriteAllText(path, """
            [
              {
                "Ssid": "duplicate-eap-ssid",
                "EapType": 13,
                "SuccessCount": 7,
                "FailCount": 2,
                "LastAttempt": "2026-01-02T03:04:05+00:00"
              },
              {
                "Ssid": "duplicate-eap-ssid",
                "EapType": 13,
                "SuccessCount": 99,
                "FailCount": 88,
                "LastAttempt": "2026-01-01T03:04:05+00:00"
              }
            ]
            """);

            var svc = new EapAuthStatsService(statsPath: path);

            svc.GetAll().Should().HaveCount(1);
            var stat = svc.GetStat("duplicate-eap-ssid", EapType.EAP_TLS);
            stat.Should().NotBeNull();
            stat!.SuccessCount.Should().Be(7);
            stat.FailCount.Should().Be(2);
            stat.LastAttempt.Should().Be(Timestamp);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void EapAuthStatsLoadTruncatesEntriesBeyondMaxEntriesKeepingFileOrder()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "eap-stats.json");
            var entries = Enumerable.Range(0, 201)
                .Select(i => new EapAuthStat($"eap-{i:000}", EapType.EAP_TLS, 1, 0, Timestamp));
            File.WriteAllText(path, JsonSerializer.Serialize(entries));

            var svc = new EapAuthStatsService(statsPath: path);

            svc.GetAll().Should().HaveCount(200);
            svc.GetAll().Select(e => e.Ssid).Should().Equal(
                Enumerable.Range(0, 200).Select(i => $"eap-{i:000}"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mwc-load-invariants-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
