using FluentAssertions;
using MWC.App.Services;
using Xunit;

namespace MWC.Core.Tests;

// ══════════════════════════════════════════════════════════════
//  BrowserLauncher — http/https のみ許可するシェル起動シンクの防御
//
//  純粋な許可判定 (IsAllowedHttpUri) は許可/拒否の両方を検証する。
//  OpenHttp の正のケース (実 http URL) はブラウザを実起動するため CI では検証せず、
//  Process.Start に到達する前に false を返す拒否契約のみを検証する。
// ══════════════════════════════════════════════════════════════
public class BrowserLauncherTests
{
    [Theory]
    [InlineData("http://www.msftconnecttest.com/redirect")]
    [InlineData("https://portal.example.com/login")]
    [InlineData("https://portal.example.com/login?session=abc#fragment")]
    public void IsAllowedHttpUriPermitsAbsoluteHttpAndHttps(string url)
    {
        BrowserLauncher.IsAllowedHttpUri(url).Should().BeTrue(
            "captive-portal hand-off URLs may use only absolute http/https URIs");
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("file://C:/Windows/System32")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ms-settings:network")]
    [InlineData("ftp://example.com/x")]
    [InlineData("mailto:a@b.com")]
    [InlineData("/relative/path")]
    [InlineData("portal.example.com/login")]
    public void IsAllowedHttpUriRefusesNonHttpOrRelative(string url)
    {
        BrowserLauncher.IsAllowedHttpUri(url).Should().BeFalse(
            "the portal hand-off must never accept file:, custom schemes, or relative URIs");
    }

    [Fact]
    public void IsAllowedHttpUriNullRefused()
    {
        BrowserLauncher.IsAllowedHttpUri((string?)null).Should().BeFalse();
        BrowserLauncher.IsAllowedHttpUri((System.Uri?)null).Should().BeFalse();
    }

    [Theory]
    [InlineData("file:///etc/passwd")]          // ローカルファイル
    [InlineData("file://C:/Windows/System32")]  // ローカルパス
    [InlineData("javascript:alert(1)")]         // スクリプトスキーム
    [InlineData("ms-settings:network")]         // カスタム OS スキーム
    [InlineData("ftp://example.com/x")]         // 非 http スキーム
    [InlineData("mailto:a@b.com")]              // mailto
    public void OpenHttpNonHttpSchemeRefused(string url)
    {
        BrowserLauncher.OpenHttp(url).Should().BeFalse(
            "non-http(s) schemes must never reach the shell-execute sink");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a uri")]
    [InlineData("/relative/path")]
    [InlineData("github.com/foo")]   // スキームなし → 絶対 URI ではない
    public void OpenHttpInvalidOrRelativeRefused(string? url)
    {
        BrowserLauncher.OpenHttp(url).Should().BeFalse(
            "only absolute http/https URIs are permitted");
    }

    [Fact]
    public void OpenHttpNullUriRefused()
    {
        BrowserLauncher.OpenHttp((System.Uri?)null).Should().BeFalse();
    }
}
