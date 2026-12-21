using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using MWC.Core.Services;
using Xunit;

namespace MWC.Core.Tests;

/// <summary>
/// AdapterPreferencesService.Load の意味的に壊れた永続化ファイルに対する回帰テスト。
/// 実ユーザーの %LocalAppData% を触らないよう、テストごとに一時ファイルを注入する。
/// </summary>
public class AdapterPreferencesLoadGuardTests
{
    [Fact]
    public void DuplicateAdapterIdKeepsFirstEntryWithoutThrowing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "adapters.json");
            var id = Guid.NewGuid();
            File.WriteAllText(path, $$"""
            [
              { "AdapterId": "{{id}}", "CustomLabel": "first", "IsEnabled": true },
              { "AdapterId": "{{id}}", "CustomLabel": "duplicate", "IsEnabled": false }
            ]
            """);

            var svc = new AdapterPreferencesService(configPath: path);

            svc.All().Should().HaveCount(1);
            svc.Get(id).CustomLabel.Should().Be("first");
            svc.Get(id).IsEnabled.Should().BeTrue();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void NullEntriesAreSkippedAndValidEntriesAreLoadedWithoutThrowing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "adapters.json");
            var id1 = Guid.NewGuid();
            var id2 = Guid.NewGuid();
            File.WriteAllText(path, $$"""
            [
              { "AdapterId": "{{id1}}", "CustomLabel": "valid-1" },
              null,
              { "AdapterId": "{{id2}}", "CustomLabel": "valid-2" }
            ]
            """);

            var svc = new AdapterPreferencesService(configPath: path);

            svc.All().Select(p => p.AdapterId).Should().BeEquivalentTo(new[] { id1, id2 });
            svc.Get(id1).CustomLabel.Should().Be("valid-1");
            svc.Get(id2).CustomLabel.Should().Be("valid-2");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void WellFormedFileLoadsAllEntriesWithoutThrowing()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "adapters.json");
            var id1 = Guid.NewGuid();
            var id2 = Guid.NewGuid();
            File.WriteAllText(path, $$"""
            [
              { "AdapterId": "{{id1}}", "CustomLabel": "first" },
              { "AdapterId": "{{id2}}", "CustomLabel": "second" }
            ]
            """);

            var svc = new AdapterPreferencesService(configPath: path);

            svc.All().Should().HaveCount(2);
            svc.Get(id1).CustomLabel.Should().Be("first");
            svc.Get(id2).CustomLabel.Should().Be("second");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }


    [Fact]
    public void UndefinedPreferredBandNormalizesToAnyWithoutLosingEntry()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "adapters.json");
            var id = Guid.NewGuid();
            File.WriteAllText(path, $$"""
            [
              { "AdapterId": "{{id}}", "CustomLabel": "valid", "PreferredBand": 999 }
            ]
            """);

            var svc = new AdapterPreferencesService(configPath: path);

            svc.All().Should().HaveCount(1);
            svc.Get(id).PreferredBand.Should().Be(BandPreference.Any);
            svc.Get(id).CustomLabel.Should().Be("valid");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void OutOfRangePreferredBandNormalizesToAnyWithoutLosingEntryOrValidEntries()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "adapters.json");
            var validId = Guid.NewGuid();
            File.WriteAllText(path, $$"""
            [
              { "AdapterId": "{{Guid.NewGuid()}}", "CustomLabel": "broken", "PreferredBand": 1e999 },
              { "AdapterId": "{{validId}}", "CustomLabel": "valid" }
            ]
            """);

            var svc = new AdapterPreferencesService(configPath: path);

            svc.All().Should().HaveCount(2);
            svc.Get(validId).CustomLabel.Should().Be("valid");
            var repaired = svc.All().Single(p => p.CustomLabel == "broken");
            repaired.PreferredBand.Should().Be(BandPreference.Any);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void NullSsidListsNormalizeToEmptyAndAutoReconnectDoesNotThrow()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "adapters.json");
            var id = Guid.NewGuid();
            File.WriteAllText(path, $$"""
            [
              {
                "AdapterId": "{{id}}",
                "IsEnabled": true,
                "AutoConnectPriority": null,
                "PinnedSsids": null
              }
            ]
            """);

            var svc = new AdapterPreferencesService(configPath: path);

            svc.Get(id).AutoConnectPriority.Should().BeEmpty();
            svc.Get(id).PinnedSsids.Should().BeEmpty();
            Action act = () => svc.IsAutoReconnectEnabled(id);
            act.Should().NotThrow();
            svc.IsAutoReconnectEnabled(id).Should().BeFalse();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void NullAndEmptySsidElementsAreRemovedAndValidEntriesAreRetained()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "adapters.json");
            var id = Guid.NewGuid();
            File.WriteAllText(path, $$"""
            [
              {
                "AdapterId": "{{id}}",
                "AutoConnectPriority": [ "Home", null, "", "Cafe" ],
                "PinnedSsids": [ null, "Pinned", "", "Office" ]
              }
            ]
            """);

            var svc = new AdapterPreferencesService(configPath: path);

            svc.Get(id).AutoConnectPriority.Should().Equal("Home", "Cafe");
            svc.Get(id).PinnedSsids.Should().Equal("Pinned", "Office");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ExactDuplicateSsidEntriesAreRemovedOnceAndOriginalOrderIsPreserved()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "adapters.json");
            var id = Guid.NewGuid();
            File.WriteAllText(path, $$"""
            [
              {
                "AdapterId": "{{id}}",
                "AutoConnectPriority": [ "One", "Two", "One", "one", "Two", "Three" ],
                "PinnedSsids": [ "A", "B", "A", "C", "B" ]
              }
            ]
            """);

            var svc = new AdapterPreferencesService(configPath: path);

            svc.Get(id).AutoConnectPriority.Should().Equal("One", "Two", "one", "Three");
            svc.Get(id).PinnedSsids.Should().Equal("A", "B", "C");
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
