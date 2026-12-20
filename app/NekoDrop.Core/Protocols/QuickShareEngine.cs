// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoDrop;

/// <summary>Common surface for out-of-process peer engines (Quick Share, Huawei Share).</summary>
/// <summary>The out-of-process bridge engines (Quick Share, Huawei Share).</summary>
public interface IBridgeEngine : IShareProtocol
{
    void SendFiles(string id, string peer, IEnumerable<string> files);
    void IShareProtocol.SendFiles(string id, string peer, IReadOnlyList<string> files) => SendFiles(id, peer, (IEnumerable<string>)files);
}

/// <summary>
/// A native plugin worker running out of process
/// beside nekodrop speaking JSON lines (peer, asked, incoming, stored, lost,
/// send) on stdout and taking look/answer/cancel/send/quit on stdin.
/// </summary>
public abstract class BridgeEngine : IBridgeEngine
{
    readonly object _gate = new();
    IBridgeWorker? _worker;
    bool _look;
    string _address = "", _name = "", _folder = "", _key = "";
    int _prefix;
    public event Action<JsonObject>? Event;
    public event Action<string>? Log;

    protected abstract string Label { get; }
    /// <summary>Raised when the worker goes away, so its requests and sends end.</summary>
    public abstract string StoppedEvent { get; }
    protected abstract bool Enabled(Settings settings);
    protected virtual IEnumerable<string> ExtraArgs(int prefix) => [];
    protected virtual void Configure(ProcessStartInfo start) { }
    /// <summary>More of the worker's input: when it changes, the worker is restarted.</summary>
    protected virtual string StartKey(Settings settings) => "";
    /// <summary>Commands written right after the worker starts, before "look".</summary>
    protected virtual IEnumerable<JsonObject> StartCommands() => [];
    /// <summary>Starts the worker; third-party modules run it in a sandbox. Null when nothing started.</summary>
    protected virtual IBridgeWorker? StartWorker(ProcessStartInfo start, Settings settings) => ProcessWorker.Start(start);
    /// <summary>A line for the log from a derived engine.</summary>
    protected void Report(string line) => Log?.Invoke(line);
    /// <summary>A stderr line of the worker as it goes to the log.</summary>
    protected virtual string LogLine(string line) => line;
    /// <summary>Writes a command to the running worker (dropped when none runs).</summary>
    protected bool Post(JsonObject command) { lock (_gate) return Write(command); }
    /// <summary>Also started when the PC has no LAN address (then --address is empty).</summary>
    protected virtual bool RunsWithoutLan => false;
    /// <summary>When true, IP/prefix changes send {"do":"network",...} in place instead of restarting the worker.</summary>
    protected virtual bool SupportsDynamicNetwork => false;
    protected abstract (string Program, string[] Args)? Launcher();
    /// <summary>An event from the worker on its way in; null drops it.</summary>
    protected virtual JsonObject? Incoming(JsonObject o) => o;
    /// <summary>A command on its way to the worker.</summary>
    protected virtual JsonObject Outgoing(JsonObject command) => command;

    // Hyper-V, WSL and VM switches are Ethernet too and a phone is never
    // behind one: skip them, as MtaEngine.PickLocalIpv4 does (#146).
    static bool IsVirtualAdapter(string description) =>
        description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
        description.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
        description.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase) ||
        description.Contains("WSL", StringComparison.OrdinalIgnoreCase);

    static (string Address, int Prefix)? Address()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                    (n.Name == "nekodrop" || n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet) &&
                    !IsVirtualAdapter(n.Description))
                .Select(n => (Name: n.Name, Props: n.GetIPProperties()))
                .Where(n => n.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                                                             !g.Address.Equals(System.Net.IPAddress.Any)))
                .OrderBy(n => n.Name == "nekodrop" ? 0 : 1)
                .SelectMany(n => n.Props.UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Where(a => { byte[] b = a.Address.GetAddressBytes(); return b[0] > 0 && b[0] < 224 &&
                    b[0] != 127 && !(b[0] == 169 && b[1] == 254); })
                .Select(a => ((string Address, int Prefix)?)(a.Address.ToString(), a.PrefixLength is > 0 and <= 32 ? a.PrefixLength : 24))
                .FirstOrDefault();
        }
        catch (NetworkInformationException) { return null; }
    }

    /// <summary>This PC's LAN address and prefix length, or null without one.</summary>
    protected virtual (string Address, int Prefix)? FindAddress() => Address();

    public void Apply(Settings settings)
    {
        lock (_gate)
        {
            var key = StartKey(settings); // also reads what RunsWithoutLan depends on
            var found = Enabled(settings) ? FindAddress() ?? (RunsWithoutLan ? ("", 0) : null) : null;
            if (found is { } next && _worker is { HasExited: false } &&
                _name == settings.DeviceName && _folder == settings.SaveFolder && _key == key)
            {
                if (_address == next.Address && _prefix == next.Prefix) return;
                if (SupportsDynamicNetwork)
                {
                    (_address, _prefix) = (next.Address, next.Prefix);
                    Write(new JsonObject { ["do"] = "network", ["address"] = next.Address, ["prefix"] = next.Prefix });
                    return;
                }
            }
            Stop();
            if (found is not { } here) return;
            if (Launcher() is not { } launch)
            { Log?.Invoke($"{Label} is unavailable in this build."); return; }
            var start = new ProcessStartInfo(launch.Program)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var arg in launch.Args.Concat(["--address", here.Address, "--name", settings.DeviceName, "--folder", settings.SaveFolder])
                                .Concat(ExtraArgs(here.Prefix)))
                start.ArgumentList.Add(arg);
            Configure(start);
            try
            {
                var worker = StartWorker(start, settings);
                if (worker is null) return;
                _worker = worker;
                (_address, _prefix, _name, _folder, _key) = (here.Address, here.Prefix, settings.DeviceName, settings.SaveFolder, key);
                worker.Output += line =>
                {
                    if (!ReferenceEquals(_worker, worker)) return;
                    try { if (JsonNode.Parse(line) is JsonObject o && Incoming(o) is { } ev) Event?.Invoke(ev); }
                    catch (JsonException) { }
                };
                worker.Error += line => Log?.Invoke(LogLine(line));
                worker.Exited += () =>
                {
                    if (ReferenceEquals(_worker, worker)) Event?.Invoke(new JsonObject { ["event"] = StoppedEvent });
                };
                worker.BeginReading();
                foreach (var command in StartCommands()) Write(command);
                Write(new JsonObject { ["do"] = "look", ["on"] = _look });
            }
            catch (Exception e) { Log?.Invoke($"{Label} start: " + e.GetType().Name); Stop(); }
        }
    }

    bool Write(JsonObject command)
    {
        try
        {
            if (_worker is not { HasExited: false } worker) return false;
            worker.WriteLine(Outgoing(command).ToJsonString());
            return true;
        }
        catch (IOException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public void Look(bool on) { lock (_gate) { _look = on; Write(new() { ["do"] = "look", ["on"] = on }); } }
    public void Answer(string id, bool accept) { lock (_gate) Write(new() { ["do"] = "answer", ["id"] = id, ["accept"] = accept }); }
    public void Cancel(string id) { lock (_gate) Write(new() { ["do"] = "cancel", ["id"] = id }); }
    public virtual void SetRadioYield(bool yield) { }
    public virtual void NotifyServiceState(JsonObject state) { }
    public virtual void SendUrls(string id, string peer, IReadOnlyList<string> urls) => throw new NotSupportedException();
    protected static JsonObject SendCommand(string id, string peer, IEnumerable<string> files) => new()
    {
        ["do"] = "send", ["id"] = id, ["peer"] = peer,
        ["files"] = new JsonArray(files.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
    };
    protected void SendFailed(string id) =>
        Event?.Invoke(new() { ["event"] = "send", ["id"] = id, ["state"] = "failed", ["reason"] = Label });
    public virtual void SendFiles(string id, string peer, IEnumerable<string> files)
    {
        lock (_gate)
            if (!Write(SendCommand(id, peer, files))) SendFailed(id);
    }

    void Stop()
    {
        if (_worker is not { } p) return;
        Write(new() { ["do"] = "quit" });
        _worker = null;
        try { if (!p.WaitForExit(1000)) p.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { p.Dispose(); }
        Event?.Invoke(new() { ["event"] = StoppedEvent });
    }

    public void Dispose() { lock (_gate) Stop(); }
}

/// <summary>Quick Share identifiers for desktop routing. Transport runs in <c>nekodrop-quickshare.exe</c>.</summary>
public static class QuickShareEngine
{
    public const string Protocol = "quickshare";
    public static bool IsPeer(string id) => id.StartsWith("qs:", StringComparison.Ordinal);
    public static bool IsRequest(string id) => id.StartsWith("qr:", StringComparison.Ordinal);
}

/// <summary>Huawei Share identifiers for desktop routing. Transport runs in <c>nekodrop-huaweishare.exe</c>.</summary>
public static class HuaweiShareEngine
{
    public const string Protocol = "huawei";
    public static bool IsPeer(string id) => id.StartsWith("hw:", StringComparison.Ordinal);
    public static bool IsRequest(string id) => id.StartsWith("hr:", StringComparison.Ordinal);
}
