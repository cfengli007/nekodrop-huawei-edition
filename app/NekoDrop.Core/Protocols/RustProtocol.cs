// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoDrop;

/// <summary>Desktop routing adapter. Only the daemon starts this protocol's process.</summary>
internal sealed class RustProtocol : IShareProtocol
{
    readonly Func<string, JsonObject, Task<bool>> _request;
    readonly PluginBridgeEngine? _plugin;

    internal RustProtocol(RustDesktop desktop, string name, PluginBridgeEngine? plugin = null)
        : this(desktop.Request, name, plugin) { }

    internal RustProtocol(Func<string, JsonObject, Task<bool>> request, string name, PluginBridgeEngine? plugin = null)
    {
        _request = request;
        Name = name;
        _plugin = plugin;
    }

    internal string Name { get; }
    internal string WireName => Name switch { "mta2" => "mta", "huawei" => "huaweishare", _ => Name };
    internal bool Active { get; private set; }
    volatile bool _looking, _yield;
    QuickShareBluetooth? _bluetooth;
    string _deviceName = "";
    internal bool Held { get; private set; }
    internal XiaomiShareEngine? PairingView { get; set; }
    bool _qrPreview;
    internal async Task<bool> PreviewPairingAsync(string folder)
    {
        if (PairingView is null) return false;
        if (Active) return true;
        _folder = folder;
        Active = _qrPreview = true;
        return await RestoreAsync();
    }
    internal Task<bool> HoldAsync()
    {
        Held = true;
        return StopAsync();
    }
    internal void Release() => Held = false;
    internal void EndPairingPreview() { if (_qrPreview) _ = StopAsync(); }
    string _folder = "", _key = "";
    public event Action<JsonObject>? Event;
    public event Action<string>? Log;

    Task<bool> Request(string method, JsonObject? args = null)
    {
        args ??= new();
        args["protocol"] = WireName;
        return _request(method, args);
    }

    internal async Task<bool> StartAsync(Settings settings)
    {
        _folder = settings.SaveFolder;
        Active = true;
        return await RestoreAsync();
    }

    internal async Task<bool> RestoreAsync()
    {
        if (!Active) return true;
        var ok = await Request("protocol.start", new() { ["folder"] = _folder, ["qrPreview"] = _qrPreview });
        if (!ok) { Active = _qrPreview = false; Log?.Invoke($"{Name} startup failed"); return false; }
        if (Active && _looking) Look(true);
        if (Active && _yield) SetRadioYield(true);
        return true;
    }

    internal Task<bool> StopAsync()
    {
        if (!Active) return Task.FromResult(true);
        Active = _qrPreview = false;
        PairingView?.Clear();
        _bluetooth?.Configure(false, _deviceName);
        return Request("protocol.stop");
    }

    internal bool IsEnabled(Settings settings) => Name switch
    {
        XiaomiShareEngine.Protocol => settings.XiaomiShareOn || _qrPreview,
        XiaomiLyraShareEngine.ProtocolName => settings.XiaomiShareOn,
        _ => true,
    };

    public void Apply(Settings settings)
    {
        if (Held) return;
        if (!IsEnabled(settings)) { _ = StopAsync(); return; }
        if (Name == QuickShareEngine.Protocol)
        {
            _bluetooth ??= new QuickShareBluetooth(PeerFound, Nudge, msg => Log?.Invoke(msg));
            _deviceName = settings.DeviceName;
            _bluetooth.Configure(true, _deviceName);
            _bluetooth.SetDiscoverable(settings.Discoverable);
        }
        _folder = settings.SaveFolder;
        var key = _plugin?.DesktopKey(settings) ?? "";
        if (Active && key == _key) return;
        _key = key;
        if (Active) _ = StopAsync();
        _ = StartAsync(settings);
    }

    internal void Started()
    {
        if (Active && _bluetooth is { } bt)
            _ = Request("quickshare.proxy", new() { ["port"] = bt.ProxyPort, ["token"] = bt.ProxyToken });
    }

    // A phone nearby started looking: announce at once instead of at the next interval.
    void Nudge()
    {
        if (Active && !_yield) _ = Request("quickshare.nudge");
    }

    void PeerFound(QuickShareBluetooth.BlePeer peer)
    {
        if (!Active || !_looking || _yield || peer.Name.Length == 0 || peer.BtMac.Length == 0) return;
        _ = Request("quickshare.peer", new()
        {
            ["id"] = peer.EndpointIdHex, ["name"] = peer.Name,
            ["mac"] = peer.BtMac, ["type"] = peer.DeviceType,
        });
    }

    public void Look(bool on)
    {
        _looking = on;
        _bluetooth?.SetLooking(on);
        if (Active) _ = Request("protocol.look", new() { ["on"] = on });
    }
    public void SetRadioYield(bool on)
    {
        _yield = on;
        _bluetooth?.SetRadioYield(on);
        if (Active) _ = Request("protocol.yield", new() { ["on"] = on });
    }
    public void Answer(string id, bool accept)
    {
        _ = Submit("answer", id, new() { ["accept"] = accept });
    }
    public void Cancel(string id)
    {
        _ = Submit("cancel", id, new());
    }
    public void SendFiles(string id, string peer, IReadOnlyList<string> files) =>
        _ = Submit("send", id, new() { ["peer"] = peer, ["files"] = JsonSerializer.SerializeToNode(files) });
    public void SendUrls(string id, string peer, IReadOnlyList<string> urls) =>
        _ = Submit("send", id, new() { ["peer"] = peer, ["urls"] = JsonSerializer.SerializeToNode(urls) });

    public void SendUiAction(string source, string id, string? peer = null)
    {
        if (!Active) return;
        var args = new JsonObject { ["source"] = source, ["id"] = id };
        if (!string.IsNullOrEmpty(peer)) args["peer"] = peer;
        _ = Request("plugin.action", args);
    }

    internal bool AirCommand(JsonObject command)
    {
        if (!Active) return false;
        var action = (string)command["do"]!;
        if (action == "look") Look((bool)command["on"]!);
        else if (action != "set") _ = Submit(action, (string)command["id"]!, command);
        return true;
    }

    async Task Submit(string action, string id, JsonObject args)
    {
        var accept = (bool?)args["accept"] == true;
        args["id"] = action != "send" ? Translate(id, false, false) : id;
        if (args["peer"] is JsonValue peer) args["peer"] = Translate((string)peer!, true, false);
        if (Active && await Request("transfer." + action, args)) return;
        if (action == "send")
            Event?.Invoke(new JsonObject { ["event"] = "send", ["id"] = id, ["state"] = "failed", ["reason"] = $"{Name} unavailable" });
        else if (action == "answer" && accept)
            Event?.Invoke(new JsonObject { ["event"] = "lost", ["id"] = id, ["reason"] = $"{Name} unavailable" });
    }

    // WPF uses legacy IDs in relay rules, history and toast activations.
    internal string Translate(string id, bool peer, bool toUi)
    {
        var (wire, ui) = (Name, peer) switch
        {
            ("mta2", true) => ("mta:", "mta2:"),
            ("mta2", false) => ("mr:", "mta:"),
            ("xiaomi", true) => ("mi:", "mx:"),
            ("xiaomi", false) => ("xr:", "mx:"),
            _ => ("", ""),
        };
        var (from, to) = toUi ? (wire, ui) : (ui, wire);
        return from.Length > 0 && id.StartsWith(from, StringComparison.Ordinal) ? to + id[from.Length..] : id;
    }

    internal void Receive(JsonObject data)
    {
        var kind = (string?)data["event"];
        if (kind == "pairing_ready" && PairingView is not null)
        {
            if (Active) PairingView.Ready((string)data["address"]!, (int)data["port"]!);
            return;
        }
        if (kind == "bt_ready" && _bluetooth is not null)
        {
            // Bluetooth and mDNS must show the same endpoint, or phones list the PC twice.
            var endpoint = Convert.FromHexString((string?)data["endpoint_id"] ?? "");
            _bluetooth.Configure(true, _deviceName, endpoint, (int?)data["port"]);
            return;
        }
        if (kind is "peer" or "peer_gone" or "asked" or "incoming" or "lost" or "stored" &&
            data["id"] is JsonValue id && id.TryGetValue<string>(out var raw))
            data["id"] = Translate(raw, kind is "peer" or "peer_gone", true);
        if (data["peer"] is JsonValue peer && peer.TryGetValue<string>(out var peerId))
            data["peer"] = Translate(peerId, true, true);
        data["protocol"] = Name;
        Event?.Invoke(data);
    }

    internal void Call(JsonObject data)
    {
        if (_plugin is null || !Active || data["args"] is not JsonObject args) return;
        var id = (string)data["id"]!;
        _plugin.DesktopCall((string)data["name"]!, args, reply =>
        {
            reply["id"] = id;
            _ = Request("plugin.reply", reply);
        });
    }

    public void Dispose()
    {
        _ = StopAsync();
        _bluetooth?.Dispose();

    }
}
