using System.Text.Json;
using FluentAssertions;
using MWC.App.Services;
using Xunit;

namespace MWC.Core.Tests;

/// <summary>
/// SettingsService.Load が読み込む SSID リストの正規化に対する回帰テスト。
/// System.Text.Json は JSON null をプロパティ初期化子より優先するため、
/// {"PinnedNetworks":null} は null リストとして materialize される。
/// </summary>
public class SettingsServiceListLoadGuardTests
{
    [Fact]
    public void NullPinnedNetworksListNormalizesToEmpty()
    {
        var settings = Deserialize("""
        { "PinnedNetworks": null }
        """);
        settings.PinnedNetworks.Should().BeNull(
            because: "this test must exercise the JSON-null input that caused the original defect");

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        normalized.PinnedNetworks.Should().BeEmpty();
    }

    [Fact]
    public void NullHiddenNetworksListNormalizesToEmpty()
    {
        var settings = Deserialize("""
        { "HiddenNetworks": null }
        """);
        settings.HiddenNetworks.Should().BeNull(
            because: "HiddenNetworks has the same JSON-null failure shape as PinnedNetworks");

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        normalized.HiddenNetworks.Should().BeEmpty();
    }

    [Fact]
    public void NullAndEmptyElementsAreRemovedAndValidEntriesAreRetained()
    {
        var settings = Deserialize("""
        {
          "PinnedNetworks": [ "Home", null, "", "Cafe" ],
          "HiddenNetworks": [ null, "Hidden", "", "Other" ]
        }
        """);

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        normalized.PinnedNetworks.Should().Equal("Home", "Cafe");
        normalized.HiddenNetworks.Should().Equal("Hidden", "Other");
    }

    [Fact]
    public void ExactDuplicatesAreRemovedOnceAndOriginalOrderIsPreserved()
    {
        var settings = Deserialize("""
        {
          "PinnedNetworks": [ "One", "Two", "One", "one", "Two", "Three" ],
          "HiddenNetworks": [ "A", "B", "A", "C", "B" ]
        }
        """);

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        // 完全一致のみ重複と見なす。"One" と "one" は別 SSID として保持する。
        normalized.PinnedNetworks.Should().Equal("One", "Two", "one", "Three");
        normalized.HiddenNetworks.Should().Equal("A", "B", "C");
    }

    [Fact]
    public void NullLanguageNormalizesToDefaultJapanese()
    {
        var settings = Deserialize("""
        { "Language": null }
        """);
        settings.Language.Should().BeNull(
            because: "this test must exercise the JSON-null input that caused the original defect");

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        normalized.Language.Should().Be("ja");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyOrWhitespaceLanguageNormalizesToDefaultJapanese(string language)
    {
        var settings = Deserialize("{ \"Language\": " + JsonSerializer.Serialize(language) + " }");

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        normalized.Language.Should().Be("ja");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("auto")]
    public void MeaningfulLanguageValuesArePreserved(string language)
    {
        var settings = Deserialize("{ \"Language\": " + JsonSerializer.Serialize(language) + " }");

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        normalized.Language.Should().Be(language);
    }

    [Fact]
    public void WellFormedListsScalarsAndUnknownFieldsRemainCompatible()
    {
        var settings = Deserialize("""
        {
          "Language": "en",
          "PinnedNetworks": [ "Office", "Office 5GHz" ],
          "HiddenNetworks": [ "Cafe" ],
          "FutureUnknownSetting": { "Enabled": true }
        }
        """);

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        normalized.Language.Should().Be("en");
        normalized.PinnedNetworks.Should().Equal("Office", "Office 5GHz");
        normalized.HiddenNetworks.Should().Equal("Cafe");
    }

    [Theory]
    [InlineData(int.MinValue)]
    [InlineData(-5)]
    public void NegativeAutoScanIntervalNormalizesToDisabled(int interval)
    {
        var settings = Deserialize("{ \"AutoScanIntervalSeconds\": " + interval + " }");

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        // 負値は消費側が「無効」として扱うため 0=無効へ寄せる。
        normalized.AutoScanIntervalSeconds.Should().Be(0);
    }

    [Theory]
    [InlineData(301)]
    [InlineData(86400)]
    [InlineData(int.MaxValue)]
    public void AutoScanIntervalAboveUiMaximumNormalizesToMaxOption(int interval)
    {
        var settings = Deserialize("{ \"AutoScanIntervalSeconds\": " + interval + " }");

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        // 設定 UI の最大選択肢は 300 秒。int.MaxValue は DispatcherTimer で
        // 約68年の間隔になり自動スキャンが黙って死ぬため、UI 上限へ寄せる。
        normalized.AutoScanIntervalSeconds.Should().Be(300);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    [InlineData(300)]
    public void InRangeAutoScanIntervalIsPreserved(int interval)
    {
        var settings = Deserialize("{ \"AutoScanIntervalSeconds\": " + interval + " }");

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        normalized.AutoScanIntervalSeconds.Should().Be(interval);
    }

    private static AppSettings Deserialize(string json)
        => JsonSerializer.Deserialize<AppSettings>(json)!;
}
