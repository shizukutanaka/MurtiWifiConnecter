using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MWC.App.ViewModels;
using MWC.Core.Models;
using MWC.Core.Services;
using MWC.Core.Tests.Fakes;
using Xunit;

namespace MWC.Core.Tests;

public class AdapterViewModelScanErrorTests
{
    [Fact]
    public async Task RefreshAsyncPermissionDeniedShowsActionableScanError()
    {
        var wifi = new FakeWifiService
        {
            ScanException = new UnauthorizedAccessException("location permission missing")
        };
        var adapter = new WifiAdapter { Id = Guid.NewGuid(), Name = "TestNic", Description = "Test" };
        var netHistory = new NetworkHistoryService(NullLogger<NetworkHistoryService>.Instance);
        var executor = new ConnectionExecutor(wifi, netHistory, NullLogger<ConnectionExecutor>.Instance);
        var vm = new AdapterViewModel(
            adapter,
            wifi,
            new SignalHistoryService(),
            new OuiLookupService(),
            NullLogger.Instance,
            new AdapterPreferencesService(),
            executor);

        await vm.RefreshAsync();

        vm.ScanErrorMessage.Should().Be(MWC.App.Resources.L.ErrorScanPermissionDenied);
        vm.ScanErrorMessage.Should().NotBeNullOrEmpty();
        vm.IsScanning.Should().BeFalse();
    }

    [Fact]
    public async Task RefreshAsyncScanFailureKeepsPreviousNetworks()
    {
        var wifi = new FakeWifiService();
        var adapter = new WifiAdapter { Id = Guid.NewGuid(), Name = "TestNic", Description = "Test" };
        var netHistory = new NetworkHistoryService(NullLogger<NetworkHistoryService>.Instance);
        var executor = new ConnectionExecutor(wifi, netHistory, NullLogger<ConnectionExecutor>.Instance);
        var vm = new AdapterViewModel(
            adapter,
            wifi,
            new SignalHistoryService(),
            new OuiLookupService(),
            NullLogger.Instance,
            new AdapterPreferencesService(),
            executor);

        await vm.RefreshAsync();
        vm.SourceNetworks.Should().HaveCount(4);

        wifi.ScanException = new UnauthorizedAccessException("location permission missing");
        await vm.RefreshAsync();

        vm.ScanErrorMessage.Should().Be(MWC.App.Resources.L.ErrorScanPermissionDenied);
        vm.SourceNetworks.Should().HaveCount(4,
            because: "a failed refresh must not replace the last known scan with an empty result");
        vm.ConnectedSsid.Should().Be("HomeNet");
    }
}
