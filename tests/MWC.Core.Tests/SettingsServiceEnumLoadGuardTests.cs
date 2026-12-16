using System.Text.Json;
using FluentAssertions;
using MWC.App.Services;
using Xunit;

namespace MWC.Core.Tests;

/// <summary>
/// SettingsService.Load が読み込む enum 値の正規化に対する回帰テスト。
/// 未知の enum 名は Deserialize 全体を失敗させ、未定義の enum 数値は
/// 例外なく未定義値のまま materialize される。どちらも 1 値の破損が
/// 他の正常な設定まで失わせないよう局所的に既定値へ戻す必要がある。
/// </summary>
public class SettingsServiceEnumLoadGuardTests
{
    [Fact]
    public void UndefinedEnumNumbersNormalizeToDefaults()
    {
        var settings = new AppSettings
        {
            Theme = (AppTheme)999,
            DisplayMode = (DisplayMode)42
        };

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        normalized.Theme.Should().Be(AppTheme.Dark);
        normalized.DisplayMode.Should().Be(DisplayMode.Simple);
    }

    [Fact]
    public void DefinedEnumValuesArePreservedByNormalization()
    {
        var settings = new AppSettings
        {
            Theme = AppTheme.Nord,
            DisplayMode = DisplayMode.Expert
        };

        var normalized = SettingsService.NormalizeLoadedSettings(settings);

        normalized.Theme.Should().Be(AppTheme.Nord);
        normalized.DisplayMode.Should().Be(DisplayMode.Expert);
    }

    [Fact]
    public void UnknownThemeNameIsReplacedWithoutLosingOtherSettings()
    {
        const string json = """
        {
          "Theme": "Neon",
          "Language": "en",
          "PinnedNetworks": [ "Home" ],
          "DisplayMode": "Expert"
        }
        """;

        using var document = JsonDocument.Parse(SettingsService.SanitizeSettingsJson(json));
        var root = document.RootElement;

        root.GetProperty("Theme").GetString().Should().Be("Dark");
        root.GetProperty("DisplayMode").GetString().Should().Be("Expert");
        root.GetProperty("Language").GetString().Should().Be("en");
        root.GetProperty("PinnedNetworks").EnumerateArray().Select(x => x.GetString()).Should().Equal("Home");
    }

    [Fact]
    public void UnknownDisplayModeNameIsReplacedWithoutLosingOtherSettings()
    {
        const string json = """
        {
          "DisplayMode": "Advanced",
          "Theme": "Light",
          "Language": "en"
        }
        """;

        using var document = JsonDocument.Parse(SettingsService.SanitizeSettingsJson(json));
        var root = document.RootElement;

        root.GetProperty("DisplayMode").GetString().Should().Be("Simple");
        root.GetProperty("Theme").GetString().Should().Be("Light");
        root.GetProperty("Language").GetString().Should().Be("en");
    }

    [Fact]
    public void DefinedEnumNameIsPreserved()
    {
        const string json = """
        { "Theme": "Nord", "DisplayMode": "Expert" }
        """;

        using var document = JsonDocument.Parse(SettingsService.SanitizeSettingsJson(json));

        document.RootElement.GetProperty("Theme").GetString().Should().Be("Nord");
        document.RootElement.GetProperty("DisplayMode").GetString().Should().Be("Expert");
    }

    [Fact]
    public void DefinedEnumNameComparisonIsCaseInsensitive()
    {
        const string json = """
        { "Theme": "nord", "DisplayMode": "expert" }
        """;

        using var document = JsonDocument.Parse(SettingsService.SanitizeSettingsJson(json));

        document.RootElement.GetProperty("Theme").GetString().Should().Be("nord");
        document.RootElement.GetProperty("DisplayMode").GetString().Should().Be("expert");
    }

    [Fact]
    public void UndefinedEnumNumberIsLeftForNormalization()
    {
        const string json = """
        { "Theme": 999, "DisplayMode": 42 }
        """;

        using var document = JsonDocument.Parse(SettingsService.SanitizeSettingsJson(json));

        document.RootElement.GetProperty("Theme").GetInt32().Should().Be(999);
        document.RootElement.GetProperty("DisplayMode").GetInt32().Should().Be(42);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void NonStringNonNumberEnumValuesAreReplaced(string value)
    {
        var json = "{ \"Theme\": " + value + ", \"DisplayMode\": " + value + " }";

        using var document = JsonDocument.Parse(SettingsService.SanitizeSettingsJson(json));

        document.RootElement.GetProperty("Theme").GetString().Should().Be("Dark");
        document.RootElement.GetProperty("DisplayMode").GetString().Should().Be("Simple");
    }


    [Theory]
    [InlineData("1e999")]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    [InlineData("1.5")]
    public void OutOfRangeOrFractionalEnumNumberIsReplacedWithoutLosingOtherSettings(string value)
    {
        var json = "{ \"Theme\": " + value + ", \"Language\": \"en\", \"PinnedNetworks\": [ \"Home\" ] }";

        using var document = JsonDocument.Parse(SettingsService.SanitizeSettingsJson(json));
        var root = document.RootElement;

        root.GetProperty("Theme").GetString().Should().Be("Dark");
        root.GetProperty("Language").GetString().Should().Be("en");
        root.GetProperty("PinnedNetworks").EnumerateArray().Select(x => x.GetString()).Should().Equal("Home");
    }

    [Theory]
    [InlineData("1e999", 300)]
    [InlineData("-1e999", 0)]
    [InlineData("2147483648", 300)]
    [InlineData("-2147483649", 0)]
    public void OutOfRangeAutoScanIntervalIsClampedWithoutLosingOtherSettings(string value, int expected)
    {
        var json = "{ \"AutoScanIntervalSeconds\": " + value + ", \"Theme\": \"Light\", \"Language\": \"en\" }";

        using var document = JsonDocument.Parse(SettingsService.SanitizeSettingsJson(json));
        var root = document.RootElement;

        root.GetProperty("AutoScanIntervalSeconds").GetInt32().Should().Be(expected);
        root.GetProperty("Theme").GetString().Should().Be("Light");
        root.GetProperty("Language").GetString().Should().Be("en");
    }

    [Fact]
    public void ValidAutoScanIntervalIsPreserved()
    {
        const string json = """
        { "AutoScanIntervalSeconds": 15, "Theme": "Light" }
        """;

        using var document = JsonDocument.Parse(SettingsService.SanitizeSettingsJson(json));

        document.RootElement.GetProperty("AutoScanIntervalSeconds").GetInt32().Should().Be(15);
        document.RootElement.GetProperty("Theme").GetString().Should().Be("Light");
    }

    [Fact]
    public void FractionalAutoScanIntervalIsReplacedWithDefaultWithoutLosingOtherSettings()
    {
        const string json = """
        { "AutoScanIntervalSeconds": 1.5, "Theme": "Light", "Language": "en" }
        """;

        using var document = JsonDocument.Parse(SettingsService.SanitizeSettingsJson(json));
        var root = document.RootElement;

        root.GetProperty("AutoScanIntervalSeconds").GetInt32().Should().Be(15);
        root.GetProperty("Theme").GetString().Should().Be("Light");
        root.GetProperty("Language").GetString().Should().Be("en");
    }

    [Fact]
    public void MalformedJsonIsReturnedUnchanged()
    {
        const string json = "{ \"Theme\": ";

        SettingsService.SanitizeSettingsJson(json).Should().Be(json);
    }
}
