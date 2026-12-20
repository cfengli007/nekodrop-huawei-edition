// SPDX-License-Identifier: GPL-2.0-only
using System.Buffers;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoDrop;

/// <summary>Pairing view model only. The Rust worker owns all sockets, keys,
/// and transfer decisions. Wi-Fi credentials never leave the QR renderer.</summary>
public sealed class XiaomiShareEngine
{
    public const string Protocol = "xiaomi";
    public const int FirstPort = 38181;
    public const int LastPort = 38200;
    public static bool IsRequest(string id) =>
        id.StartsWith("mx:", StringComparison.Ordinal);
    /// <summary>Its senders' peer ids (receive only: a send to one fails with a reason).</summary>
    public static bool IsPeer(string id) =>
        id.StartsWith("mx:", StringComparison.Ordinal);

    string _name = Environment.MachineName;
    public XiaomiPairingInfo? Pairing { get; private set; }
    internal void Clear() => Pairing = null;
    internal void UseName(string name) => _name = name;
    internal void Ready(string address, int port)
    {
        if (!IPAddress.TryParse(address, out var ip) || !IsPrivateOrLoopback(ip) ||
            port is < FirstPort or > LastPort) return;
        string mac = "02:00:00:00:00:01";
        try
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(ip)));
            if (nic is not null) mac = FormatMac(nic.GetPhysicalAddress());
        }
        catch (NetworkInformationException) { }
        Pairing = new XiaomiPairingInfo(address, port, mac);
    }

    public string PairingPayload(string ssid, string networkKey)
    {
        XiaomiPairingInfo pairing = Pairing ?? throw new InvalidOperationException(L.T("mx.err.notReady"));
        return BuildPairingPayload(_name, pairing.Address, pairing.Port, pairing.Mac, ssid, networkKey);
    }

    internal static string BuildPairingPayload(
        string deviceName, string address, int port, string mac, string ssid, string networkKey)
    {
        var ap = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            ss = ssid,
            pd = networkKey,
            ip = address,
            pt = port,
        })));
        var bt = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            ad = mac,
            fiveg = 1,
            p2 = 1,
        }).Replace("\"fiveg\"", "\"5g\"", StringComparison.Ordinal)));
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(deviceName)))[..10].ToLowerInvariant();
        var outer = JsonSerializer.Serialize(new
        {
            ap,
            bt,
            ic = 1,
            id,
            nm = deviceName,
            rq = 0,
            sa = 1,
            vs = 34805,
        });
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(outer));
    }

    public static XiaomiNetworkHint ReadNetworkHint()
    {
        var address = PickLocalIpv4();
        var (ssid, networkKey) = ReadWifiProfile();
        return new XiaomiNetworkHint(address?.Address ?? "", ssid, networkKey, address?.Mac ?? "");
    }

    static (string Ssid, string NetworkKey) ReadWifiProfile()
    {
        string ssid = "";
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("netsh")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var arg in new[] { "wlan", "show", "interfaces" })
                psi.ArgumentList.Add(arg);
            using var process = System.Diagnostics.Process.Start(psi);
            if (process is null) return ("", "");
            var text = process.StandardOutput.ReadToEnd();
            process.WaitForExit(3000);
            foreach (var line in text.Split('\n'))
            {
                var clean = line.Trim();
                if (!clean.Contains("SSID", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("BSSID", StringComparison.OrdinalIgnoreCase))
                    continue;
                var colon = clean.IndexOf(':');
                if (colon > 0)
                {
                    ssid = clean[(colon + 1)..].Trim();
                    break;
                }
            }
        }
        catch (Exception) { return ("", ""); }
        // The Wi-Fi password is never read from Windows (netsh ... key=clear): the
        // user types it into the pairing window only when the phone needs it.
        return (ssid, "");
    }

    static (string Address, string Mac)? PickLocalIpv4()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && !IsVirtualAdapter(n) &&
                    (n.Name == "nekodrop" ||
                     n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet))
                .Select(n => (Nic: n, Props: n.GetIPProperties()))
                .Where(x => x.Props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !g.Address.Equals(IPAddress.Any)))
                .OrderBy(x => x.Nic.Name == "nekodrop" ? 2 :
                              x.Nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 0 : 1)
                .SelectMany(x => x.Props.UnicastAddresses.Select(a => (x.Nic, Address: a.Address)))
                .Where(x => x.Address.AddressFamily == AddressFamily.InterNetwork)
                .Where(x => IsPrivateOrLoopback(x.Address))
                .Select(x => ((string Address, string Mac)?)(
                    x.Address.ToString(), FormatMac(x.Nic.GetPhysicalAddress())))
                .FirstOrDefault();
        }
        catch (NetworkInformationException) { return null; }
    }

    static bool IsVirtualAdapter(NetworkInterface n)
    {
        if (string.Equals(n.Name, "nekodrop", StringComparison.OrdinalIgnoreCase)) return false;
        var text = n.Name + " " + n.Description;
        foreach (var token in new[]
                 {
                     "vEthernet", "Hyper-V", "WSL", "VirtualBox", "VMware", "ZeroTier",
                     "OpenVPN", "WireGuard", "Tailscale", "TAP-Windows", "Virtual",
                 })
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static bool IsPrivateOrLoopback(IPAddress address)
    {
        if (IPAddress.IsLoopback(address)) return true;
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4 &&
            (bytes[0] == 10 ||
             bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
             bytes[0] == 192 && bytes[1] == 168 ||
             bytes[0] == 100 && bytes[1] is >= 64 and <= 127 ||
             bytes[0] == 169 && bytes[1] == 254);
    }

    static string FormatMac(PhysicalAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 6
            ? string.Join(':', bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)))
            : "02:00:00:00:00:01";
    }

}

public sealed record XiaomiPairingInfo(string Address, int Port, string Mac);
public sealed record XiaomiNetworkHint(string Address, string Ssid, string NetworkKey, string Mac);
