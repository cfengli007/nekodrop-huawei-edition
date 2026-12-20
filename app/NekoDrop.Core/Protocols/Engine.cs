// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.Json.Nodes;

namespace NekoDrop;

/// <summary>AirDrop commands go through the Rust daemon, never a second worker.</summary>
public sealed class Engine
{
    internal RustProtocol? Remote { get; set; }
    public bool Running => Remote?.Active == true;

    public async Task StartAsync(Settings s)
    {
        if (s.ServiceId.Length != 12)
        {
            s.ServiceId = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
            s.Save();
        }
        if (Remote is null) throw new IOException("AirDrop requires nekodrop-cli.exe and nekodrop-airdrop.exe");
        if (!await Remote.StartAsync(s))
        {
            await Remote.StopAsync();
            throw new IOException("AirDrop daemon unavailable");
        }
    }

    bool Send(JsonObject command) => Remote?.AirCommand(command) == true;

    public void Look(bool on) => Send(new JsonObject { ["do"] = "look", ["on"] = on });
    public bool Answer(string id, bool accept) => Send(new JsonObject { ["do"] = "answer", ["id"] = id, ["accept"] = accept });
    public void Cancel(string id) => Send(new JsonObject { ["do"] = "cancel", ["id"] = id });

    public bool SendFiles(string id, string peer, IEnumerable<string> files, byte[]? fileIcon = null)
    {
        var list = new JsonArray();
        foreach (var f in files) list.Add(f);
        var cmd = new JsonObject { ["do"] = "send", ["id"] = id, ["peer"] = peer, ["files"] = list };
        if (fileIcon is { Length: >= 16 and <= 98_304 })
            cmd["icon"] = Convert.ToBase64String(fileIcon);
        return Send(cmd);
    }

    public bool SendUrls(string id, string peer, IEnumerable<string> urls)
    {
        var list = new JsonArray();
        foreach (var u in urls) list.Add(u);
        return Send(new JsonObject { ["do"] = "send", ["id"] = id, ["peer"] = peer, ["urls"] = list });
    }

    public void Apply(Settings s) =>
        Send(new JsonObject
        {
            ["do"] = "set",
            ["name"] = s.DeviceName,
            ["folder"] = s.SaveFolder,
            ["ask"] = s.Ask,
            ["preserveTimestamps"] = s.PreserveTimestamps,
        });

    public async Task<bool> StopAsync() => Remote is { Active: true } remote && await remote.StopAsync();
}
