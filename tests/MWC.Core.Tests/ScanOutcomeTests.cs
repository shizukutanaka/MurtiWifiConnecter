using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MWC.Core.Abstractions;
using MWC.Core.Models;
using MWC.Core.Services;
using MWC.Core.Tests.Fakes;
using Xunit;

namespace MWC.Core.Tests;

public class ScanOutcomeTests
{
    [Fact]
    public void ClassifyUnauthorizedAccessAsPermissionDenied()
    {
        ScanErrorClassifier.Classify(new UnauthorizedAccessException("denied"))
            .Should().Be(ScanError.PermissionDenied);
    }

    [Fact]
    public void ClassifyOrdinaryExceptionAsFailed()
    {
        ScanErrorClassifier.Classify(new InvalidOperationException("wlan api failed"))
            .Should().Be(ScanError.Failed);
    }

    [Fact]
    public async Task FakeSuccessfulScanHasNoError()
    {
        var fake = new FakeWifiService();

        var outcome = await fake.ScanWithStatusAsync(FakeWifiService.AdapterId1);

        outcome.Error.Should().Be(ScanError.None);
        outcome.Networks.Should().HaveCount(4);
    }

    [Fact]
    public async Task FakePermissionFailureReturnsPermissionDeniedOutcome()
    {
        var fake = new FakeWifiService
        {
            ScanException = new UnauthorizedAccessException("location permission missing")
        };

        var outcome = await fake.ScanWithStatusAsync(FakeWifiService.AdapterId1);

        outcome.Error.Should().Be(ScanError.PermissionDenied);
        outcome.Networks.Should().BeEmpty();
        fake.ScanCallCount.Should().Be(1);
    }

    [Fact]
    public async Task FakeOrdinaryFailureReturnsFailedOutcome()
    {
        var fake = new FakeWifiService
        {
            ScanException = new InvalidOperationException("scan failed")
        };

        var outcome = await fake.ScanWithStatusAsync(FakeWifiService.AdapterId1);

        outcome.Error.Should().Be(ScanError.Failed);
        outcome.Networks.Should().BeEmpty();
    }

    [Fact]
    public async Task DefaultInterfaceImplementationConvertsLegacyScanException()
    {
        IWifiService svc = new LegacyThrowingWifiService(
            new UnauthorizedAccessException("location permission missing"));

        var outcome = await svc.ScanWithStatusAsync(FakeWifiService.AdapterId1);

        outcome.Error.Should().Be(ScanError.PermissionDenied);
        outcome.Networks.Should().BeEmpty();
    }

    [Fact]
    public async Task ScanCancellationStillPropagates()
    {
        var fake = new FakeWifiService
        {
            ScanException = new OperationCanceledException("cancelled")
        };
        var cancelled = false;

        try
        {
            await fake.ScanWithStatusAsync(FakeWifiService.AdapterId1);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        cancelled.Should().BeTrue(because: "cancellation is control flow, not a scan failure result");
    }

    /// <summary>
    /// ScanWithStatusAsync を実装しない従来実装。既定インターフェース実装の検証用。
    /// </summary>
    private sealed class LegacyThrowingWifiService : IWifiService
    {
        private readonly Exception _scanException;

        public LegacyThrowingWifiService(Exception scanException) => _scanException = scanException;

        public Task<IReadOnlyList<WifiAdapter>> GetAdaptersAsync(CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<IReadOnlyList<WifiNetwork>> ScanAsync(Guid adapterId, CancellationToken ct = default)
            => throw _scanException;
        public Task<bool> RegisterProfileAsync(Guid adapterId, string profileXml, bool overwrite, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<ConnectionResult> ConnectAsync(Guid adapterId, string profileName, string ssid,
            TimeSpan timeout, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<bool> DisconnectAsync(Guid adapterId, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<bool> DeleteProfileAsync(Guid adapterId, string profileName, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> ListProfilesAsync(Guid adapterId, CancellationToken ct = default)
            => throw new NotSupportedException();
        public async IAsyncEnumerable<WifiEvent> SubscribeEventsAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
