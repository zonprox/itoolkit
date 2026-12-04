namespace IToolkit.App.Native;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using IToolkit.Core.Abstractions;
using IToolkit.Core.Models;

public class WindowsNetworkService : INetworkService
{
    private static readonly HttpClient HttpClient = new(new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(60)
    };
    private readonly IProcessRunner _processRunner;

    public WindowsNetworkService(IProcessRunner processRunner)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
    }

    public bool PingHost(string host, int timeoutMs = 2000)
    {
        try
        {
            using var ping = new Ping();
            var reply = ping.Send(host, timeoutMs);
            return reply.Status == IPStatus.Success;
        }
        catch { return false; }
    }

    public bool TestPort(string host, int port, int timeoutMs = 2000)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            client.ConnectAsync(host, port, cts.Token).AsTask().GetAwaiter().GetResult();
            return client.Connected;
        }
        catch { return false; }
    }

    internal static bool IsHiddenSystemAdapter(NetworkInterfaceType interfaceType, string? name, string? description)
    {
        if (interfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
        {
            return true;
        }

        string safeName = name ?? string.Empty;
        if (safeName.StartsWith("Local Area Connection*", StringComparison.OrdinalIgnoreCase) ||
            safeName.Contains("Loopback", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string safeDesc = description ?? string.Empty;
        return safeDesc.Contains("Wi-Fi Direct Virtual", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("Hosted Network Virtual", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("Software Loopback", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("Kernel Debug", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("Teredo", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("ISATAP", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("6to4", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("Npcap Loopback", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("Filter", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("Packet Scheduler", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("WFP", StringComparison.OrdinalIgnoreCase) ||
               safeDesc.Contains("LightWeight", StringComparison.OrdinalIgnoreCase);
    }

    public IEnumerable<NetworkAdapterInfo> GetAdapters()
    {
        var all = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus != OperationalStatus.NotPresent &&
                          !IsHiddenSystemAdapter(nic.NetworkInterfaceType, nic.Name, nic.Description))
            .ToList();

        // Drop binding/filter sub-entries such as "Wi-Fi-QoS Packet Scheduler-0000" that extend another adapter's name.
        var topLevel = all.Where(nic => !all.Any(other =>
            !ReferenceEquals(other, nic) &&
            other.Name.Length < nic.Name.Length &&
            nic.Name.StartsWith(other.Name + "-", StringComparison.OrdinalIgnoreCase)));

        return topLevel
            .OrderByDescending(nic => nic.OperationalStatus == OperationalStatus.Up)
            .ThenBy(nic => nic.Name, StringComparer.OrdinalIgnoreCase)
            .Select(nic =>
            {
                var ipProps = nic.GetIPProperties();
                var ipv4Unicast = ipProps.UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);

                var ips = ipProps.UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork || a.Address.AddressFamily == AddressFamily.InterNetworkV6)
                    .OrderBy(a => a.Address.AddressFamily != AddressFamily.InterNetwork)
                    .Select(a => a.Address.ToString())
                    .ToList();

                string? subnetMask = ipv4Unicast?.IPv4Mask?.ToString();
                string? gateway = ipProps.GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(System.Net.IPAddress.Any))
                    ?.ToString();
                var dnsServers = ipProps.DnsAddresses
                    .Where(d => d.AddressFamily == AddressFamily.InterNetwork)
                    .Select(d => d.ToString())
                    .ToList();

                bool dhcpEnabled = true;
                int? mtu = null;
                try
                {
                    var v4Props = ipProps.GetIPv4Properties();
                    if (v4Props != null)
                    {
                        dhcpEnabled = v4Props.IsDhcpEnabled;
                        mtu = v4Props.Mtu;
                    }
                }
                catch
                {
                    // Non-IPv4 or disconnected adapter
                }

                byte[] macBytes = nic.GetPhysicalAddress().GetAddressBytes();
                string mac = macBytes.Length > 0
                    ? string.Join(":", macBytes.Select(b => b.ToString("X2")))
                    : string.Empty;

                return new NetworkAdapterInfo(
                    nic.Id,
                    nic.Name,
                    nic.Description,
                    mac,
                    nic.OperationalStatus.ToString(),
                    ips,
                    DhcpEnabled: dhcpEnabled,
                    SubnetMask: subnetMask,
                    DefaultGateway: gateway,
                    DnsServers: dnsServers,
                    Mtu: mtu,
                    SpeedBitsPerSecond: nic.Speed > 0 ? nic.Speed : 0);
            })
            .ToList();
    }

    public bool RestartAdapter(string adapterName)
    {
        var res1 = _processRunner.Run("netsh", $"interface set interface \"{adapterName}\" disable");
        var res2 = _processRunner.Run("netsh", $"interface set interface \"{adapterName}\" enable");
        return res1.ExitCode == 0 && res2.ExitCode == 0;
    }

    public bool FlushDns() => _processRunner.Run("ipconfig", "/flushdns").ExitCode == 0;
    public bool ResetWinsock() => _processRunner.Run("netsh", "winsock reset").ExitCode == 0;
    public bool ResetTcpIp() => _processRunner.Run("netsh", "int ip reset").ExitCode == 0;
    public bool ReleaseRenewDhcp()
    {
        _processRunner.Run("ipconfig", "/release");
        return _processRunner.Run("ipconfig", "/renew").ExitCode == 0;
    }

    public bool DownloadFile(string url, string destinationPath)
    {
        try
        {
            return DownloadFileAsync(url, destinationPath).GetAwaiter().GetResult();
        }
        catch { return false; }
    }

    public async Task<bool> DownloadFileAsync(string url, string destinationPath, CancellationToken cancellationToken = default)
    {
        try
        {
            var dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using var response = await HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await stream.CopyToAsync(fileStream, 81920, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch { return false; }
    }

    public string DownloadString(string url)
    {
        try
        {
            return DownloadStringAsync(url).GetAwaiter().GetResult();
        }
        catch { return string.Empty; }
    }

    public async Task<string> DownloadStringAsync(string url, CancellationToken cancellationToken = default)
    {
        try
        {
            return await HttpClient.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch { return string.Empty; }
    }
}
