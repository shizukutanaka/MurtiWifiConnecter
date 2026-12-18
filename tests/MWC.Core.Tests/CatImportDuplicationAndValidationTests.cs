using System;
using System.Linq;
using FluentAssertions;
using MWC.Core.Models;
using MWC.Core.Services;
using Xunit;

namespace MWC.Core.Tests;

public class CatImportDuplicationAndValidationTests
{
    private static readonly string[] ExpectedServerNames =
        { "radius1.example.ac.jp", "radius2.example.ac.jp" };

    private const string NoNamespaceXml = """
        <EAPIdentityProviderList>
          <EAPIdentityProvider>
            <SSID>eduroam</SSID>
            <AuthenticationMethods>
              <AuthenticationMethod><EAPMethod><Type>25</Type></EAPMethod></AuthenticationMethod>
            </AuthenticationMethods>
            <CredentialApplicability>
              <IEEE80211>
                <ServerName>radius1.example.ac.jp</ServerName>
                <ServerName>radius2.example.ac.jp</ServerName>
                <CA>AQID</CA>
              </IEEE80211>
            </CredentialApplicability>
            <ProviderInfo><DisplayName>Example University</DisplayName></ProviderInfo>
          </EAPIdentityProvider>
        </EAPIdentityProviderList>
        """;

    [Fact]
    public void NoNamespaceDocumentDoesNotDuplicateServerNames()
    {
        var profile = new CatImportService().ParseEapConfig(NoNamespaceXml).Single();

        profile.ServerNames.Should().BeEquivalentTo(ExpectedServerNames);
    }

    [Fact]
    public void NoNamespaceDocumentDoesNotDuplicateCaThumbprints()
    {
        var profile = new CatImportService().ParseEapConfig(NoNamespaceXml).Single();

        profile.CaThumbprints.Should().HaveCount(1);
    }

    [Fact]
    public void UndefinedEapTypeProviderIsSkippedWithoutDiscardingValidProviders()
    {
        const string xml = """
            <EAPIdentityProviderList>
              <EAPIdentityProvider>
                <SSID>broken</SSID>
                <AuthenticationMethods>
                  <AuthenticationMethod><EAPMethod><Type>999</Type></EAPMethod></AuthenticationMethod>
                </AuthenticationMethods>
                <CredentialApplicability>
                  <IEEE80211><ServerName>radius-broken.example.ac.jp</ServerName></IEEE80211>
                </CredentialApplicability>
                <ProviderInfo><DisplayName>Broken University</DisplayName></ProviderInfo>
              </EAPIdentityProvider>
              <EAPIdentityProvider>
                <SSID>eduroam</SSID>
                <AuthenticationMethods>
                  <AuthenticationMethod><EAPMethod><Type>25</Type></EAPMethod></AuthenticationMethod>
                </AuthenticationMethods>
                <CredentialApplicability>
                  <IEEE80211><ServerName>radius-good.example.ac.jp</ServerName></IEEE80211>
                </CredentialApplicability>
                <ProviderInfo><DisplayName>Good University</DisplayName></ProviderInfo>
              </EAPIdentityProvider>
            </EAPIdentityProviderList>
            """;

        var profiles = new CatImportService().ParseEapConfig(xml);

        profiles.Should().HaveCount(1);
        profiles[0].EapType.Should().Be(EapType.PEAP_MSCHAPv2);
        profiles[0].ServerNames.Should().Contain("radius-good.example.ac.jp");
    }

    [Fact]
    public void DocumentContainingOnlyAnUndefinedEapTypeHasNoValidProvider()
    {
        const string xml = """
            <EAPIdentityProviderList>
              <EAPIdentityProvider>
                <SSID>eduroam</SSID>
                <AuthenticationMethods>
                  <AuthenticationMethod><EAPMethod><Type>999</Type></EAPMethod></AuthenticationMethod>
                </AuthenticationMethods>
                <CredentialApplicability>
                  <IEEE80211><ServerName>radius.example.ac.jp</ServerName></IEEE80211>
                </CredentialApplicability>
              </EAPIdentityProvider>
            </EAPIdentityProviderList>
            """;

        Action act = () => new CatImportService().ParseEapConfig(xml);

        act.Should().Throw<FormatException>().WithMessage("*No valid EAPIdentityProvider*");
    }

    [Fact]
    public void NamespacedDocumentStillDoesNotDuplicateServerNamesOrCaThumbprints()
    {
        const string xml = """
            <EAPIdentityProviderList xmlns="urn:example:cat">
              <EAPIdentityProvider>
                <SSID>eduroam</SSID>
                <AuthenticationMethods>
                  <AuthenticationMethod><EAPMethod><Type>25</Type></EAPMethod></AuthenticationMethod>
                </AuthenticationMethods>
                <CredentialApplicability>
                  <IEEE80211>
                    <ServerName>radius1.example.ac.jp</ServerName>
                    <ServerName>radius2.example.ac.jp</ServerName>
                    <CA>AQID</CA>
                  </IEEE80211>
                </CredentialApplicability>
                <ProviderInfo><DisplayName>Example University</DisplayName></ProviderInfo>
              </EAPIdentityProvider>
            </EAPIdentityProviderList>
            """;

        var profile = new CatImportService().ParseEapConfig(xml).Single();

        profile.ServerNames.Should().HaveCount(2);
        profile.CaThumbprints.Should().HaveCount(1);
    }
}
