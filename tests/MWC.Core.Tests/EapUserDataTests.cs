using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MWC.Core.Abstractions;
using MWC.Core.Models;
using MWC.Core.Profile;
using MWC.Core.Services;
using MWC.Core.Tests.Fakes;
using Xunit;

namespace MWC.Core.Tests;

// ══════════════════════════════════════════════════════════════
//  EapUserDataXmlBuilder — PEAP-MSCHAPv2 / EAP-TTLS XML 生成とエスケープ
// ══════════════════════════════════════════════════════════════
public class EapUserDataXmlBuilderTests
{
    private static readonly XNamespace EapHostUserCredNs = "http://www.microsoft.com/provisioning/EapHostUserCredentials";
    private static readonly XNamespace EapCommonNs       = "http://www.microsoft.com/provisioning/EapCommon";
    private static readonly XNamespace BaseEapUserV1Ns   = "http://www.microsoft.com/provisioning/BaseEapUserPropertiesV1";
    private static readonly XNamespace MsPeapUserV1Ns    = "http://www.microsoft.com/provisioning/MsPeapUserPropertiesV1";
    private static readonly XNamespace MsChapV2UserV1Ns  = "http://www.microsoft.com/provisioning/MsChapV2UserPropertiesV1";
    private static readonly XNamespace EapTtlsUserV1Ns   = "http://www.microsoft.com/provisioning/EapTtlsUserPropertiesV1";

    private static WifiProfileSpec PeapSpec(
        AuthMethod auth = AuthMethod.WPA2Enterprise,
        string? username = "student@univ.ac.jp",
        string? password = "test-eap-password",
        string? domain = null) => new()
    {
        Ssid     = "eduroam",
        Auth     = auth,
        EapType  = EapType.PEAP_MSCHAPv2,
        Username = username,
        Password = password,
        Domain   = domain,
        ServerNames = new[] { "radius.univ.ac.jp" },
    };

    private static WifiProfileSpec TtlsSpec(
        AuthMethod auth = AuthMethod.WPA2Enterprise,
        string? username = "student@univ.ac.jp",
        string? password = "test-ttls-password",
        string? domain = "anonymous@univ.ac.jp") => new()
    {
        Ssid     = "eduroam",
        Auth     = auth,
        EapType  = EapType.EAP_TTLS,
        Username = username,
        Password = password,
        Domain   = domain,
        ServerNames = new[] { "radius.univ.ac.jp" },
    };

    [Fact]
    public void PeapMsChapV2EmitsValidEapHostUserCredentialsSchema()
    {
        var xml = EapUserDataXmlBuilder.Build(PeapSpec());
        xml.Should().StartWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");

        var doc = XDocument.Parse(xml);
        doc.Root!.Name.Should().Be(EapHostUserCredNs + "EapHostUserCredentials");

        // EapMethod: Type 25 (PEAP), AuthorId 0
        var eapMethod = doc.Root.Element(EapHostUserCredNs + "EapMethod");
        eapMethod.Should().NotBeNull();
        eapMethod!.Element(EapCommonNs + "Type")!.Value.Should().Be("25");
        eapMethod.Element(EapCommonNs + "AuthorId")!.Value.Should().Be("0");

        // Outer PEAP + Inner MSCHAPv2 (Type 26)
        var outerEap = doc.Root.Element(EapHostUserCredNs + "Credentials")!
            .Element(BaseEapUserV1Ns + "Eap");
        outerEap.Should().NotBeNull();
        outerEap!.Element(BaseEapUserV1Ns + "Type")!.Value.Should().Be("25");

        var peapType = outerEap.Element(MsPeapUserV1Ns + "EapType");
        peapType.Should().NotBeNull();
        // Domain 未指定時は RoutingIdentity に実ユーザー名が入る
        peapType!.Element(MsPeapUserV1Ns + "RoutingIdentity")!.Value.Should().Be("student@univ.ac.jp");

        var innerEap = peapType.Element(BaseEapUserV1Ns + "Eap");
        innerEap.Should().NotBeNull();
        innerEap!.Element(BaseEapUserV1Ns + "Type")!.Value.Should().Be("26");

        var chap = innerEap.Element(MsChapV2UserV1Ns + "EapType");
        chap.Should().NotBeNull();
        chap!.Element(MsChapV2UserV1Ns + "Username")!.Value.Should().Be("student@univ.ac.jp");
        chap.Element(MsChapV2UserV1Ns + "Password")!.Value.Should().Be("test-eap-password");
        chap.Element(MsChapV2UserV1Ns + "LogonDomain")!.Value.Should().Be(string.Empty);
    }

    [Fact]
    public void PeapWithDomainUsesDomainAsRoutingIdentityWithoutPollutingLogonDomain()
    {
        var xml = EapUserDataXmlBuilder.Build(PeapSpec(
            username: "real.user@univ.ac.jp",
            password: "real-password",
            domain: "anonymous@univ.ac.jp"));

        var doc = XDocument.Parse(xml);
        doc.Descendants(MsPeapUserV1Ns + "RoutingIdentity").Single().Value
            .Should().Be("anonymous@univ.ac.jp");
        doc.Descendants(MsChapV2UserV1Ns + "Username").Single().Value
            .Should().Be("real.user@univ.ac.jp");
        doc.Descendants(MsChapV2UserV1Ns + "Password").Single().Value
            .Should().Be("real-password");
        doc.Descendants(MsChapV2UserV1Ns + "LogonDomain").Single().Value
            .Should().Be(string.Empty);
    }

    [Theory]
    [InlineData(AuthMethod.WPA2Enterprise)]
    [InlineData(AuthMethod.WPA3Enterprise)]
    [InlineData(AuthMethod.WPA3Enterprise192)]
    public void PeapBuildsForAllEnterpriseAuthMethods(AuthMethod auth)
    {
        var spec = PeapSpec(auth: auth);
        EapUserDataXmlBuilder.RequiresUserData(spec).Should().BeTrue();
        var doc = XDocument.Parse(EapUserDataXmlBuilder.Build(spec));
        doc.Descendants(MsChapV2UserV1Ns + "Username").Single().Value.Should().Be("student@univ.ac.jp");
        doc.Descendants(MsChapV2UserV1Ns + "Password").Single().Value.Should().Be("test-eap-password");
    }

    [Fact]
    public void EapTtlsEmitsValidEapTtlsUserPropertiesSchemaMatchingProfileAuthorId()
    {
        var spec = TtlsSpec();
        var xml = EapUserDataXmlBuilder.Build(spec);
        xml.Should().StartWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");

        var doc = XDocument.Parse(xml);
        doc.Root!.Name.Should().Be(EapHostUserCredNs + "EapHostUserCredentials");

        // Microsoft native EAP-TTLS provider uses Type 21 + AuthorId 311
        var eapMethod = doc.Root.Element(EapHostUserCredNs + "EapMethod");
        eapMethod.Should().NotBeNull();
        eapMethod!.Element(EapCommonNs + "Type")!.Value.Should().Be("21");
        eapMethod.Element(EapCommonNs + "AuthorId")!.Value.Should().Be("311");

        // ProfileXmlBuilder の EAP-TTLS 側 AuthorId とも一致していること
        var profileDoc = XDocument.Parse(ProfileXmlBuilder.Build(spec));
        profileDoc.Descendants(EapCommonNs + "AuthorId").Single().Value.Should().Be("311");

        var ttls = doc.Root.Element(EapHostUserCredNs + "Credentials")!
            .Element(EapTtlsUserV1Ns + "EapTtls");
        ttls.Should().NotBeNull();
        ttls!.Element(EapTtlsUserV1Ns + "Username")!.Value.Should().Be("student@univ.ac.jp");
        ttls.Element(EapTtlsUserV1Ns + "Password")!.Value.Should().Be("test-ttls-password");

        // PEAP / MSCHAPv2 の要素は含まない
        doc.Descendants(MsPeapUserV1Ns + "EapType").Should().BeEmpty();
        doc.Descendants(MsChapV2UserV1Ns + "EapType").Should().BeEmpty();
    }

    [Fact]
    public void PeapEscapesXmlSpecialCharactersAndBlocksInjection()
    {
        const string trickyUser   = "u&<\"'>/name";
        const string trickyPass   = "p<1>&\"2\"'3</MsChapV2:Password><Injected/>";
        const string trickyDomain = "anon&<\"'>@univ.example";

        var xml = EapUserDataXmlBuilder.Build(PeapSpec(
            username: trickyUser,
            password: trickyPass,
            domain: trickyDomain));

        // 生 XML 上で閉じタグやインジェクション要素が展開されていないこと
        xml.Should().Contain("&lt;");
        xml.Should().Contain("&gt;");
        xml.Should().Contain("&amp;");
        xml.Should().NotContain("<Injected/>");

        var doc = XDocument.Parse(xml);
        doc.Descendants(MsPeapUserV1Ns + "RoutingIdentity").Single().Value.Should().Be(trickyDomain);
        doc.Descendants(MsChapV2UserV1Ns + "Username").Single().Value.Should().Be(trickyUser);
        doc.Descendants(MsChapV2UserV1Ns + "Password").Single().Value.Should().Be(trickyPass);
        doc.Descendants().Any(e => e.Name.LocalName == "Injected").Should().BeFalse();
    }

    [Fact]
    public void EapTtlsEscapesXmlSpecialCharactersAndBlocksInjection()
    {
        const string trickyUser = "user<&>\"'@realm";
        const string trickyPass = "pw<&>\"'</Password><Evil>1</Evil>";

        var xml = EapUserDataXmlBuilder.Build(TtlsSpec(
            username: trickyUser,
            password: trickyPass));

        xml.Should().Contain("&lt;");
        xml.Should().Contain("&gt;");
        xml.Should().Contain("&amp;");
        xml.Should().NotContain("<Evil>");

        var doc = XDocument.Parse(xml);
        doc.Descendants(EapTtlsUserV1Ns + "Username").Single().Value.Should().Be(trickyUser);
        doc.Descendants(EapTtlsUserV1Ns + "Password").Single().Value.Should().Be(trickyPass);
        doc.Descendants().Any(e => e.Name.LocalName == "Evil").Should().BeFalse();
    }

    [Theory]
    [InlineData(AuthMethod.Open)]
    [InlineData(AuthMethod.OWE)]
    [InlineData(AuthMethod.WEP)]
    [InlineData(AuthMethod.WPAPSK)]
    [InlineData(AuthMethod.WPA2PSK)]
    [InlineData(AuthMethod.WPA3SAE)]
    [InlineData(AuthMethod.WPA3Transition)]
    public void NonEnterpriseAuthDoesNotRequireUserDataAndRejectsBuild(AuthMethod auth)
    {
        var spec = new WifiProfileSpec
        {
            Ssid       = "HomeNet",
            Auth       = auth,
            Passphrase = "passphrase123",
            EapType    = EapType.PEAP_MSCHAPv2,
            Username   = "alice",
            Password   = "secret",
        };

        EapUserDataXmlBuilder.RequiresUserData(spec).Should().BeFalse();
        var act = () => EapUserDataXmlBuilder.Build(spec);
        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(EapType.EAP_TLS)]
    [InlineData(EapType.EAP_AKA)]
    public void UnsupportedEapTypesDoNotRequireUserDataAndThrowNotSupported(EapType eapType)
    {
        var spec = new WifiProfileSpec
        {
            Ssid     = "CorpNet",
            Auth     = AuthMethod.WPA2Enterprise,
            EapType  = eapType,
            Username = "alice",
            Password = "secret",
        };

        EapUserDataXmlBuilder.RequiresUserData(spec).Should().BeFalse();
        var act = () => EapUserDataXmlBuilder.Build(spec);
        act.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void MissingCredentialsReturnsFalseForRequiresUserDataAndRejectsBuild()
    {
        var noPassword = PeapSpec(password: null);
        var noUsername = PeapSpec(username: "");
        var noEap      = PeapSpec() with { EapType = null };

        EapUserDataXmlBuilder.RequiresUserData(noPassword).Should().BeFalse();
        EapUserDataXmlBuilder.RequiresUserData(noUsername).Should().BeFalse();
        EapUserDataXmlBuilder.RequiresUserData(noEap).Should().BeFalse();

        ((Action)(() => EapUserDataXmlBuilder.Build(noPassword))).Should().Throw<ArgumentException>();
        ((Action)(() => EapUserDataXmlBuilder.Build(noUsername))).Should().Throw<ArgumentException>();
        ((Action)(() => EapUserDataXmlBuilder.Build(noEap))).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void InvalidControlCharInPasswordThrowsWithoutLeakingPassword()
    {
        const string secretWithControl = "TopSecret\u0001Pass99!";
        ArgumentException? caught = null;
        try
        {
            EapUserDataXmlBuilder.Build(PeapSpec(password: secretWithControl));
        }
        catch (ArgumentException ex)
        {
            caught = ex;
        }

        caught.Should().NotBeNull();
        caught!.Message.Should().NotContain("TopSecret");
        caught.Message.Should().NotContain("Pass99!");
        caught.ToString().Should().NotContain("TopSecret");
    }
}

// ══════════════════════════════════════════════════════════════
//  ConnectionExecutor — Enterprise EAP user data 順序・失敗処理・秘密情報非漏洩
// ══════════════════════════════════════════════════════════════
public class ConnectionExecutorEapUserDataTests
{
    private static readonly XNamespace MsChapV2UserV1Ns = "http://www.microsoft.com/provisioning/MsChapV2UserPropertiesV1";
    private static readonly XNamespace EapTtlsUserV1Ns  = "http://www.microsoft.com/provisioning/EapTtlsUserPropertiesV1";

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var line = formatter(state, exception);
            if (exception is not null)
                line += " | EX: " + exception;
            Entries.Add(line);
        }
    }

    private sealed class MinimalLegacyWifiService : IWifiService
    {
        public int ConnectCallCount { get; private set; }

        public Task<IReadOnlyList<WifiAdapter>> GetAdaptersAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<WifiAdapter>>(Array.Empty<WifiAdapter>());
        public Task<IReadOnlyList<WifiNetwork>> ScanAsync(Guid adapterId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<WifiNetwork>>(Array.Empty<WifiNetwork>());
        public Task<bool> RegisterProfileAsync(Guid adapterId, string profileXml, bool overwrite, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task<ConnectionResult> ConnectAsync(Guid adapterId, string profileName, string ssid, TimeSpan timeout, CancellationToken ct = default)
        {
            ConnectCallCount++;
            return Task.FromResult(ConnectionResult.Ok(ssid, true, false));
        }
        public Task<bool> DisconnectAsync(Guid adapterId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> DeleteProfileAsync(Guid adapterId, string profileName, CancellationToken ct = default) => Task.FromResult(true);
        public Task<IReadOnlyList<string>> ListProfilesAsync(Guid adapterId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public async IAsyncEnumerable<WifiEvent> SubscribeEventsAsync([EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    [Fact]
    public async Task PeapConnectRegistersProfileThenSetsEapUserDataThenConnects()
    {
        const string sentinelPassword = "S3nt1n3l-Peap<&>Pass!";
        var adapterId = FakeWifiService.AdapterId1;
        var wifi = new FakeWifiService
        {
            NextRegisterResult       = true,
            NextSetEapUserDataResult = EapUserDataResult.Ok,
            NextConnectResult        = ConnectionResult.Ok("eduroam", true, false),
        };
        var logger = new CapturingLogger<ConnectionExecutor>();
        var histPath = TestHistoryPath.Fresh();
        var history = new NetworkHistoryService(null, histPath);
        var exec = new ConnectionExecutor(wifi, history, logger);

        var spec = new WifiProfileSpec
        {
            Ssid        = "eduroam",
            Auth        = AuthMethod.WPA2Enterprise,
            EapType     = EapType.PEAP_MSCHAPv2,
            Username    = "student@univ.ac.jp",
            Password    = sentinelPassword,
            Domain      = "anonymous@univ.ac.jp",
            ServerNames = new[] { "radius.univ.ac.jp" },
        };

        var result = await exec.ConnectAsync(adapterId, spec);

        result.Success.Should().BeTrue();
        wifi.CallOrder.Should().Equal("RegisterProfile", "SetProfileEapUserData", "Connect");
        wifi.RegisterCallCount.Should().Be(1);
        wifi.SetEapUserDataCallCount.Should().Be(1);
        wifi.ConnectCallCount.Should().Be(1);

        // プロファイル XML 自体はパスワードを含まないこと
        wifi.LastRegisterXml.Should().NotBeNull();
        wifi.LastRegisterXml!.Should().NotContain(sentinelPassword);

        // EAP user data が対象アダプター・プロファイル名 (= SSID)・資格情報 XML で渡されていること
        wifi.LastEapUserDataArgs.Should().NotBeNull();
        var eapArgs = wifi.LastEapUserDataArgs!.Value;
        eapArgs.AdapterId.Should().Be(adapterId);
        eapArgs.ProfileName.Should().Be("eduroam");
        var eapDoc = XDocument.Parse(eapArgs.EapUserDataXml);
        eapDoc.Descendants(MsChapV2UserV1Ns + "Username").Single().Value.Should().Be("student@univ.ac.jp");
        eapDoc.Descendants(MsChapV2UserV1Ns + "Password").Single().Value.Should().Be(sentinelPassword);

        // ログおよび履歴ファイルにパスワードが出ていないこと
        string.Join("\n", logger.Entries).Should().NotContain(sentinelPassword);
        if (File.Exists(histPath))
            File.ReadAllText(histPath).Should().NotContain(sentinelPassword);
    }

    [Fact]
    public async Task EapTtlsConnectRegistersProfileThenSetsEapUserDataThenConnects()
    {
        const string sentinelPassword = "S3nt1n3l-Ttls&\"Pass!";
        var adapterId = FakeWifiService.AdapterId1;
        var wifi = new FakeWifiService
        {
            NextRegisterResult       = true,
            NextSetEapUserDataResult = EapUserDataResult.Ok,
            NextConnectResult        = ConnectionResult.Ok("CampusTTLS", true, false),
        };
        var exec = new ConnectionExecutor(
            wifi, new NetworkHistoryService(null, TestHistoryPath.Fresh()),
            NullLogger<ConnectionExecutor>.Instance);

        var spec = new WifiProfileSpec
        {
            Ssid        = "CampusTTLS",
            Auth        = AuthMethod.WPA3Enterprise,
            EapType     = EapType.EAP_TTLS,
            Username    = "researcher@univ.ac.jp",
            Password    = sentinelPassword,
            ServerNames = new[] { "radius.univ.ac.jp" },
        };

        var result = await exec.ConnectAsync(adapterId, spec);

        result.Success.Should().BeTrue();
        wifi.CallOrder.Should().Equal("RegisterProfile", "SetProfileEapUserData", "Connect");
        wifi.LastEapUserDataArgs.Should().NotBeNull();
        wifi.LastEapUserDataArgs!.Value.ProfileName.Should().Be("CampusTTLS");

        var eapDoc = XDocument.Parse(wifi.LastEapUserDataArgs.Value.EapUserDataXml);
        eapDoc.Descendants(EapTtlsUserV1Ns + "Username").Single().Value.Should().Be("researcher@univ.ac.jp");
        eapDoc.Descendants(EapTtlsUserV1Ns + "Password").Single().Value.Should().Be(sentinelPassword);
    }

    [Theory]
    [InlineData(AuthMethod.Open,    "")]
    [InlineData(AuthMethod.OWE,     "")]
    [InlineData(AuthMethod.WPA2PSK, "passphrase1234")]
    [InlineData(AuthMethod.WPA3SAE, "passphrase1234")]
    public async Task NonEnterpriseDoesNotCallSetProfileEapUserData(AuthMethod auth, string passphrase)
    {
        var wifi = new FakeWifiService
        {
            NextRegisterResult = true,
            NextConnectResult  = ConnectionResult.Ok("HomeNet", true, false),
        };
        var exec = new ConnectionExecutor(
            wifi, new NetworkHistoryService(null, TestHistoryPath.Fresh()),
            NullLogger<ConnectionExecutor>.Instance);

        var spec = new WifiProfileSpec
        {
            Ssid       = "HomeNet",
            Auth       = auth,
            Passphrase = passphrase,
            // 仮に Enterprise 用フィールドに値が入っていても非 Enterprise では無視すること
            Username   = "ignored-user",
            Password   = "ignored-pass",
        };

        var result = await exec.ConnectAsync(FakeWifiService.AdapterId1, spec);

        result.Success.Should().BeTrue();
        wifi.SetEapUserDataCallCount.Should().Be(0);
        wifi.CallOrder.Should().Equal("RegisterProfile", "Connect");
    }

    [Fact]
    public async Task EapTlsWithoutCredentialsDoesNotCallSetProfileEapUserData()
    {
        var wifi = new FakeWifiService
        {
            NextRegisterResult = true,
            NextConnectResult  = ConnectionResult.Ok("CorpTls", true, false),
        };
        var exec = new ConnectionExecutor(
            wifi, new NetworkHistoryService(null, TestHistoryPath.Fresh()),
            NullLogger<ConnectionExecutor>.Instance);

        var spec = new WifiProfileSpec
        {
            Ssid        = "CorpTls",
            Auth        = AuthMethod.WPA2Enterprise,
            EapType     = EapType.EAP_TLS,
            ServerNames = new[] { "radius.corp.example" },
        };

        var result = await exec.ConnectAsync(FakeWifiService.AdapterId1, spec);

        result.Success.Should().BeTrue();
        wifi.SetEapUserDataCallCount.Should().Be(0);
        wifi.CallOrder.Should().Equal("RegisterProfile", "Connect");
    }

    [Theory]
    [InlineData(ConnectionFailure.InsufficientPrivilege)]
    [InlineData(ConnectionFailure.InvalidProfile)]
    [InlineData(ConnectionFailure.ProfileRejected)]
    [InlineData(ConnectionFailure.OsError)]
    public async Task EapUserDataFailureAbortsBeforeConnectAndReturnsReason(ConnectionFailure expectedFailure)
    {
        const string sentinelPassword = "S3nt1n3l-FailCase-987!";
        var wifi = new FakeWifiService
        {
            NextRegisterResult       = true,
            NextSetEapUserDataResult = EapUserDataResult.Fail(expectedFailure),
            NextConnectResult        = ConnectionResult.Ok("eduroam", true, false),
        };
        var logger = new CapturingLogger<ConnectionExecutor>();
        var eapStats = IsolatedStores.NewEapStatsService();
        var ssid = EapTestSsid.Unique("EapUserDataFail_");
        var exec = new ConnectionExecutor(
            wifi, new NetworkHistoryService(null, TestHistoryPath.Fresh()),
            logger, eapStats);

        var spec = new WifiProfileSpec
        {
            Ssid     = ssid,
            Auth     = AuthMethod.WPA2Enterprise,
            EapType  = EapType.PEAP_MSCHAPv2,
            Username = "student@univ.ac.jp",
            Password = sentinelPassword,
        };

        var result = await exec.ConnectAsync(FakeWifiService.AdapterId1, spec);

        result.Success.Should().BeFalse();
        result.Failure.Should().Be(expectedFailure);
        wifi.CallOrder.Should().Equal("RegisterProfile", "SetProfileEapUserData");
        wifi.ConnectCallCount.Should().Be(0, because: "must not proceed to ConnectAsync when EAP user data registration failed");

        var stat = eapStats.GetStat(ssid, EapType.PEAP_MSCHAPv2);
        stat.Should().NotBeNull();
        stat!.FailCount.Should().Be(1);
        stat.SuccessCount.Should().Be(0);

        // 失敗時のログにもパスワードは含まれないこと
        string.Join("\n", logger.Entries).Should().NotContain(sentinelPassword);
    }

    [Fact]
    public async Task RegisterProfileFailureSkipsEapUserDataAndConnect()
    {
        var wifi = new FakeWifiService
        {
            NextRegisterResult = false,
            NextConnectResult  = ConnectionResult.Ok("eduroam", true, false),
        };
        var exec = new ConnectionExecutor(
            wifi, new NetworkHistoryService(null, TestHistoryPath.Fresh()),
            NullLogger<ConnectionExecutor>.Instance);

        var spec = new WifiProfileSpec
        {
            Ssid     = "eduroam",
            Auth     = AuthMethod.WPA2Enterprise,
            EapType  = EapType.PEAP_MSCHAPv2,
            Username = "student@univ.ac.jp",
            Password = "pw",
        };

        var result = await exec.ConnectAsync(FakeWifiService.AdapterId1, spec);

        result.Success.Should().BeFalse();
        result.Failure.Should().Be(ConnectionFailure.OsError);
        wifi.SetEapUserDataCallCount.Should().Be(0);
        wifi.ConnectCallCount.Should().Be(0);
        wifi.CallOrder.Should().Equal("RegisterProfile");
    }

    [Fact]
    public async Task EapUserDataExceptionReturnsOsErrorWithoutConnectingOrLeakingPassword()
    {
        const string sentinelPassword = "S3nt1n3l-ExCase-555!";
        var wifi = new FakeWifiService
        {
            NextRegisterResult      = true,
            SetEapUserDataException = new InvalidOperationException("simulated native error"),
        };
        var logger = new CapturingLogger<ConnectionExecutor>();
        var exec = new ConnectionExecutor(
            wifi, new NetworkHistoryService(null, TestHistoryPath.Fresh()),
            logger);

        var spec = new WifiProfileSpec
        {
            Ssid     = "eduroam",
            Auth     = AuthMethod.WPA2Enterprise,
            EapType  = EapType.PEAP_MSCHAPv2,
            Username = "student@univ.ac.jp",
            Password = sentinelPassword,
        };

        var result = await exec.ConnectAsync(FakeWifiService.AdapterId1, spec);

        result.Success.Should().BeFalse();
        result.Failure.Should().Be(ConnectionFailure.OsError);
        wifi.ConnectCallCount.Should().Be(0);
        string.Join("\n", logger.Entries).Should().NotContain(sentinelPassword);
    }

    [Fact]
    public async Task DefaultIWifiServiceImplementationFailsClosedAndPreventsConnect()
    {
        var legacy = new MinimalLegacyWifiService();
        var exec = new ConnectionExecutor(
            legacy, new NetworkHistoryService(null, TestHistoryPath.Fresh()),
            NullLogger<ConnectionExecutor>.Instance);

        var spec = new WifiProfileSpec
        {
            Ssid     = "eduroam",
            Auth     = AuthMethod.WPA2Enterprise,
            EapType  = EapType.PEAP_MSCHAPv2,
            Username = "student@univ.ac.jp",
            Password = "secret-password",
        };

        var result = await exec.ConnectAsync(FakeWifiService.AdapterId1, spec);

        result.Success.Should().BeFalse();
        result.Failure.Should().Be(ConnectionFailure.OsError);
        legacy.ConnectCallCount.Should().Be(0);
    }
}
