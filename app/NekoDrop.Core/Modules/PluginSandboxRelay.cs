// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoDrop;

public sealed partial class PluginBridgeEngine
{
    readonly Dictionary<long, Action<JsonObject>> _desktopReplies = [];
    long _desktopSeq;

    internal string DesktopKey(Settings settings) => StartKey(settings);

    internal void DesktopCall(string name, JsonObject args, Action<JsonObject> reply)
    {
        var seq = --_desktopSeq;
        _desktopReplies[seq] = reply;
        if (!Calls.TryGetValue(name, out var permission) || !Allows(permission) || Call is null)
        {
            Reply(seq, false, "unavailable");
            return;
        }
        if (name == "show_dialog")
        {
            try { ModuleDialog.Parse(args); }
            catch (FormatException e) { Reply(seq, false, e.Message); return; }
            if (_dialogs.Enter(Environment.TickCount64) is { } wait) { Reply(seq, false, wait); return; }
            _dialogRun = _run;
        }
        else if (name == "set_bar")
        {
            try { ModuleBar.Parse(args); }
            catch (FormatException e) { Reply(seq, false, e.Message); return; }
        }
        else if (name == "set_menu")
        {
            try { ModuleMenu.Parse(args); }
            catch (FormatException e) { Reply(seq, false, e.Message); return; }
        }
        Call.Invoke(this, name, args, seq);
    }

    internal void DesktopStopped() => _desktopReplies.Clear();

    // The WinRT handles belong to this sandbox instance. Never pass them to
    // WPF or reuse them in the next worker.
    async Task RelayRadioAsync(IBridgeWorker worker, string name, JsonObject args)
    {
        long seq = args["seq"]?.GetValue<long>() ?? 0;
        var answer = new JsonObject();
        try
        {
            if (Manifest.Api < 2 || !Allows(PluginPermissions.Bluetooth)) throw new IOException("permission denied");
            args.Remove("call");
            args.Remove("seq");
            if (ModuleLinks.Handles(name) && _links is { } links)
                answer = await links.HandleAsync(name, args);
            else if (_bluetooth is not { } bluetooth) throw new IOException("unavailable");
            else if (bluetooth.Handle(name, args) is { } error) throw new IOException(error);
            answer["ok"] = true;
        }
        catch (Exception e) when (e is IOException or FormatException or InvalidOperationException or ArgumentException)
        {
            answer = new JsonObject { ["ok"] = false, ["error"] = e.Message };
        }
        answer["do"] = "reply";
        answer["seq"] = seq;
        try
        {
            worker.WriteLine(answer.ToJsonString());
            if (ModuleLinks.Handles(name) && (bool?)answer["ok"] == true) _links?.Answered(answer);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException) { }
    }

    // Narrow process boundary for Rust. Resolve the installed module locally.
    // Never accept a program path, capabilities or ACL grants from the worker.
    public static async Task<int> RunSandboxAsync(string id, string address, string prefix)
    {
        if (!ModuleSettings.IsId(id)) return 2;
        string dir = Path.Combine(AppContext.BaseDirectory, "plugins", id);
        var manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(dir, "plugin.json")));
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "nekodrop", "settings.json");
        var settings = File.Exists(file) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(file)) ?? throw new InvalidDataException() : new Settings();
        if (manifest.Id != id || settings.PluginsOff.Contains(id)) return 2;
        var engine = new PluginBridgeEngine(manifest, dir);
        // The daemon passes stderr on to engine.log.
        engine.Log += Console.Error.WriteLine;
        engine.StartKey(settings);
        if (address.Length == 0 && !engine.RunsWithoutLan) return 2;
        if (engine.Launcher() is not { } launch) return 2;
        var start = new ProcessStartInfo(launch.Program) { WorkingDirectory = dir, UseShellExecute = false };
        foreach (var arg in launch.Args.Concat(new[] { "--address", address, "--name", settings.DeviceName,
                     "--folder", settings.SaveFolder, "--prefix", prefix, "--data", engine.DataFolder }))
            start.ArgumentList.Add(arg);
        using var worker = engine.StartWorker(start, settings);
        if (worker is null) return 1;
        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        worker.Exited += () => exit.TrySetResult();
        worker.Error += line => engine.Report(engine.LogLine(line));
        worker.Output += line =>
        {
            try
            {
                if (JsonNode.Parse(line) is not JsonObject msg) return;
                if ((string?)msg["call"] is { } name && Calls.TryGetValue(name, out var permission)
                    && permission == PluginPermissions.Bluetooth)
                {
                    _ = engine.RelayRadioAsync(worker, name, msg);
                    return;
                }
                if ((string?)msg["event"] == "send" && (string?)msg["id"] is { } sendId &&
                    (string?)msg["state"] is "sent" or "done" or "declined" or "cancelled" or "failed")
                    engine._sent.Release(sendId);
                Console.WriteLine(msg.ToJsonString());
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or IOException) { }
        };
        try
        {
            foreach (var cmd in engine.StartCommands()) worker.WriteLine(cmd.ToJsonString());
            Console.WriteLine(JsonSerializer.Serialize(new { ready = true, denied = engine._denied }));
            worker.BeginReading();
            while (!worker.HasExited)
            {
                var read = Task.Run(Console.ReadLine);
                if (await Task.WhenAny(read, exit.Task) == exit.Task || await read is not { } line) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (JsonNode.Parse(line) is not JsonObject cmd) continue;
                if ((string?)cmd["do"] == "quit") break;
                if ((string?)cmd["do"] == "radio_yield")
                {
                    var yieldRadio = (bool?)cmd["on"] == true;
                    engine._bluetooth?.SetYield(yieldRadio);
                    engine._links?.SetYield(yieldRadio);
                    if (!manifest.HasCapability(PluginCapabilities.RadioYield)) continue;
                }
                if ((string?)cmd["do"] == "send")
                {
                    if (!engine.Allows(PluginPermissions.SendFiles)) return 2;
                    engine._sent.Grant((string)cmd["id"]!, cmd["files"]!.Deserialize<string[]>()!);
                }
                worker.WriteLine(line);
            }
            return 0;
        }
        finally
        {
            try
            {
                if (!worker.HasExited)
                {
                    try { worker.WriteLine("""{"do":"quit"}"""); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
                    if (!worker.WaitForExit(700)) worker.Kill();
                }
            }
            finally { engine._sent.ReleaseAll(); }
        }
    }
}
