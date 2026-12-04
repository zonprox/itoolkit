namespace IToolkit.Tests.Services;

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using IToolkit.App.Native;
using IToolkit.App.ViewModels;
using IToolkit.Core.Abstractions;
using IToolkit.Core.Models;
using IToolkit.Core.Safety;
using IToolkit.Tests.TestDoubles;
using Xunit;

public class PerformanceOptimizationTests
{
    private sealed class SlowTelemetryService : ISystemTelemetryService
    {
        public int CallCount;
        public string ActiveTask { get; private set; } = "Idle";

        public void SetActiveTask(string taskDescription) => ActiveTask = taskDescription;

        public TelemetrySnapshot GetSnapshot() => new(
            "Windows 11", "24H2", true, 12.5, 4_000_000_000, 16_000_000_000,
            100_000_000_000, 500_000_000_000, true, ActiveTask);

        public async Task<TelemetrySnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref CallCount);
            await Task.Delay(120, cancellationToken);
            return GetSnapshot();
        }
    }

    [Fact]
    public void WindowsTelemetryService_SubsequentSnapshots_AvoidBlockingWmiCpuPoll()
    {
        var fs = new MockFileSystemService();
        var reg = new MockRegistryService();
        var elevation = new ElevationGuard();
        var wmi = new MockWmiService();

        var telemetry = new WindowsTelemetryService(elevation, fs, wmi, reg);

        // Warm up static specs and initial CPU baseline sample
        _ = telemetry.GetSnapshot();

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 5; i++)
        {
            var snap = telemetry.GetSnapshot();
            Assert.InRange(snap.CpuUsagePercentage, 0.0, 100.0);
        }
        sw.Stop();

        // 5 snapshots must complete well under 1000ms (previously >5000ms with WMI LoadPercentage)
        Assert.True(sw.ElapsedMilliseconds < 1000, $"Expected 5 snapshots < 1000ms, took {sw.ElapsedMilliseconds}ms.");
    }

    [Fact]
    public async Task TelemetryHeaderViewModel_RefreshTelemetryAsync_PreventsOverlappingReentrancy()
    {
        var slowService = new SlowTelemetryService();
        using var vm = new TelemetryHeaderViewModel(slowService);
        vm.StopPolling();

        // Wait for any initial timer tick to finish
        await Task.Delay(180);
        int before = Volatile.Read(ref slowService.CallCount);

        var t1 = vm.RefreshTelemetryAsync();
        var t2 = vm.RefreshTelemetryAsync();
        var t3 = vm.RefreshTelemetryAsync();
        await Task.WhenAll(t1, t2, t3);

        int callsDuringOverlap = Volatile.Read(ref slowService.CallCount) - before;
        Assert.Equal(1, callsDuringOverlap);
    }

    [Fact]
    public void ActivityConsoleViewModel_CapsRetainedEntries_UnderHighLogVolume()
    {
        var logger = new TestActivityLogger();
        using var console = new ActivityConsoleViewModel(logger);

        for (int i = 0; i < 5100; i++)
        {
            logger.LogInfo("PerfTest", $"Entry {i}");
        }

        Assert.Equal(5000, console.TotalCount);
        Assert.Equal(5000, console.FilteredEntries.Count);
        Assert.Equal("Entry 5099", console.FilteredEntries[^1].Message);
    }

    [Fact]
    public void ActivityLogger_PersistentWriter_WritesAllEntriesAndDisposesCleanly()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"itoolkit_perf_log_{Guid.NewGuid():N}");
        try
        {
            string logPath;
            using (var logger = new ActivityLogger(tempRoot))
            {
                logPath = logger.LogFilePath;
                for (int i = 0; i < 50; i++)
                {
                    logger.Log(LogLevel.Info, "PerfTest", $"Line {i}");
                }
            }

            Assert.True(File.Exists(logPath));
            string[] lines = File.ReadAllLines(logPath);
            Assert.Equal(50, lines.Length);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void WindowsNetworkService_FiltersHiddenLoopbackTunnelAndWifiDirectAdapters()
    {
        Assert.True(WindowsNetworkService.IsHiddenSystemAdapter(
            System.Net.NetworkInformation.NetworkInterfaceType.Loopback, "Loopback Pseudo-Interface 1", "Software Loopback Interface 1"));
        Assert.True(WindowsNetworkService.IsHiddenSystemAdapter(
            System.Net.NetworkInformation.NetworkInterfaceType.Tunnel, "Teredo Tunneling Pseudo-Interface", "Microsoft Teredo Tunneling Adapter"));
        Assert.True(WindowsNetworkService.IsHiddenSystemAdapter(
            System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211, "Local Area Connection* 9", "Microsoft Wi-Fi Direct Virtual Adapter"));
        Assert.True(WindowsNetworkService.IsHiddenSystemAdapter(
            System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, "Kernel Debug", "Microsoft Kernel Debug Network Adapter"));

        Assert.True(WindowsNetworkService.IsHiddenSystemAdapter(
            System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211, "Wi-Fi-QoS Packet Scheduler-0000", "Intel(R) Wireless-AC 9462-QoS Packet Scheduler-0000"));
        Assert.True(WindowsNetworkService.IsHiddenSystemAdapter(
            System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211, "Wi-Fi-WFP 802.3 MAC Layer LightWeight Filter-0000", "Intel(R) Wireless-AC 9462-WFP 802.3 MAC Layer LightWeight Filter-0000"));
        Assert.False(WindowsNetworkService.IsHiddenSystemAdapter(
            System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211, "Wi-Fi", "Intel(R) Wireless-AC 9462"));
        Assert.False(WindowsNetworkService.IsHiddenSystemAdapter(
            System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, "Ethernet", "Realtek PCIe GbE Family Controller"));
        Assert.False(WindowsNetworkService.IsHiddenSystemAdapter(
            (System.Net.NetworkInformation.NetworkInterfaceType)53, "OpenVPN TAP-Windows6", "TAP-Windows Adapter V9"));
    }
}
