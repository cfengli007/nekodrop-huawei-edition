// SPDX-License-Identifier: GPL-2.0-only
// dotnet run --project app/RustCoreBridge.Tests -- rust/target/debug/nekodrop-cli.exe
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NekoDrop;

if (args is ["--fixture"])
{
    Console.Error.Write(new string('x', 256 * 1024));
    string? deferred = null;
    while (Console.ReadLine() is { } line)
    {
        var req = JsonNode.Parse(line)!;
        var method = (string?)req["method"];
        var reply = JsonSerializer.Serialize(new { id = (long)req["id"]!, ok = true, result = method });
        if (method == "crash") return;
        if (method == "stall") continue;
        if (method == "pause")
        {
            Console.WriteLine("""{"event":"paused","data":{}}""");
            Thread.Sleep(500);
        }
        if (method == "defer")
        {
            deferred = reply;
            Console.WriteLine("""{"event":"ready","data":{}}""");
            continue;
        }
        if (method == "late" && deferred != null) Console.WriteLine(deferred);
        Console.WriteLine(reply);
        if (method != "late" && deferred != null) Console.WriteLine(deferred);
        deferred = null;
    }
    return;
}

static void Check(bool passed, string message)
{
    if (!passed) throw new Exception(message);
}

var cli = Path.GetFullPath(args.Single());
var root = Directory.CreateTempSubdirectory("nekodrop-rpc-");
try
{
    Process Launch(bool fixture)
    {
        var start = new ProcessStartInfo(fixture ? Environment.ProcessPath! : cli)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = root.FullName,
        };
        start.Environment["LOCALAPPDATA"] = root.FullName;
        start.ArgumentList.Add(fixture ? "--fixture" : "daemon");
        if (!fixture) start.ArgumentList.Add("--events");
        return Process.Start(start)!;
    }

    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    int launches = 0;
    using (var client = new RustCoreBridge.DaemonSession(() => { launches++; return Launch(true); }, TimeSpan.FromSeconds(2)))
    {
        var first = client.CallAsync("defer");
        await client.Events.ReadAsync(limit.Token);
        Check((string?)(await client.CallAsync("second"))?["result"] == "second", "out-of-order second");
        Check((string?)(await first)?["result"] == "defer", "out-of-order first");
        using var cancel = new CancellationTokenSource();
        var cancelled = client.CallAsync("defer", ct: cancel.Token);
        await client.Events.ReadAsync(limit.Token);
        cancel.Cancel();
        try { await cancelled; throw new Exception("expected cancellation"); }
        catch (OperationCanceledException) { }
        Check((string?)(await client.CallAsync("late"))?["result"] == "late" && launches == 1, "late response");
        var paused = client.CallAsync("pause");
        await client.Events.ReadAsync(limit.Token);
        using var interrupt = new CancellationTokenSource();
        var large = client.CallAsync("large", new JsonObject { ["text"] = new string('x', 1024 * 1024) }, interrupt.Token);
        interrupt.Cancel();
        try { await large; throw new Exception("expected cancellation during write"); }
        catch (OperationCanceledException) { }
        Check(!paused.IsCompleted, "caller waited for blocked pipe");
        Check(await paused != null && await client.CallAsync("after") != null && launches == 1, "frame was truncated");
        var pending = client.CallAsync("stall");
        Check(await client.CallAsync("crash") == null && await pending == null, "disconnect");
        Check(await client.CallAsync("restart") != null && launches == 2, "restart without replay");
        Check(await client.CallAsync("stall") == null, "deadline");
        Check(await client.CallAsync("recover") != null && launches == 3, "timeout recovery");
    }

    using (var client = new RustCoreBridge.DaemonSession(() => Launch(false), TimeSpan.FromSeconds(5)))
    {
        var settings = new JsonObject { ["DeviceName"] = "测试" };
        var saved = await client.CallAsync("settings.set", settings);
        Check((bool?)saved?["result"]?["saved"] == true, "save");
        async Task ExpectEvent(string name)
        {
            while ((string?)(await client.Events.ReadAsync(limit.Token))["event"] != name) { }
        }
        await ExpectEvent("settings.changed");
        var status = await client.CallAsync("runtime.status");
        Check((bool?)status?["result"]?["settingsLoaded"] == true, "runtime settings");
        Check((await client.CallAsync("plugins.reload"))?["result"]?["plugins"] != null, "reload");
        await ExpectEvent("plugins.changed");
        Check((string?)(await client.CallAsync("settings.get"))?["result"]?["DeviceName"] == "测试", "round trip");
        // Verify desktop.load / desktop.save (unknown field preservation, optional key reset, Chinese path).
        var settingsFile = Path.Combine(root.FullName, "nekodrop", "settings.json");
        var rawDoc = JsonNode.Parse(File.ReadAllText(settingsFile))!.AsObject();
        rawDoc["FutureKey"] = "keep-me";
        rawDoc["CustomSaveFolder"] = Path.Combine(root.FullName, "旧中文目录");
        rawDoc["PluginSettings"] = new JsonObject { ["demo"] = new JsonObject { ["k"] = "v" } };
        File.WriteAllText(settingsFile, rawDoc.ToJsonString());
        var deskLoaded = await client.CallAsync("desktop.load");
        Check((string?)deskLoaded?["result"]?["FutureKey"] == "keep-me", "desktop.load unknown field");
        var chineseFolder = Path.Combine(root.FullName, "中文接收目录");
        var deskSaved = await client.CallAsync("desktop.save", new JsonObject
        {
            ["settings"] = new JsonObject { ["DeviceName"] = "中文主机", ["Language"] = "zh" },
            ["folder"] = chineseFolder,
        });
        Check((bool?)deskSaved?["result"]?["saved"] == true, "desktop.save");
        await ExpectEvent("settings.changed");
        var deskAfter = await client.CallAsync("desktop.load");
        Check((string?)deskAfter?["result"]?["DeviceName"] == "中文主机", "desktop.save device name");
        Check((string?)deskAfter?["result"]?["FutureKey"] == "keep-me", "desktop.save preserves unknown");
        Check(deskAfter?["result"]?["CustomSaveFolder"] is null && deskAfter?["result"]?["PluginSettings"] is null,
            "desktop.save clears omitted optional keys");
        // Verify history.save / history.list round-trip with Chinese filename and path.
        var histSaved = await client.CallAsync("history.save", new JsonObject
        {
            ["items"] = new JsonArray
            {
                new JsonObject
                {
                    ["Id"] = "h1", ["Direction"] = "received", ["Peer"] = "手机",
                    ["Name"] = "报告.pdf", ["Paths"] = new JsonArray { Path.Combine(chineseFolder, "报告.pdf") },
                    ["Status"] = "done",
                }
            }
        });
        Check((bool?)histSaved?["result"]?["saved"] == true, "history.save");
        var histList = await client.CallAsync("history.list");
        Check((string?)histList?["result"]?[0]?["Name"] == "报告.pdf", "history.list round trip");
        // Verify corrupt settings.json is never overwritten.
        File.WriteAllText(settingsFile, "{corrupt");
        Check((bool?)(await client.CallAsync("desktop.load"))?["ok"] == false, "corrupt desktop.load rejected");
        Check((bool?)(await client.CallAsync("desktop.save", new JsonObject
        {
            ["settings"] = new JsonObject { ["DeviceName"] = "should-not-overwrite" }
        }))?["ok"] == false, "corrupt desktop.save rejected");
        Check(File.ReadAllText(settingsFile) == "{corrupt", "corrupt settings untouched");
        var replies = await Task.WhenAll(Enumerable.Range(0, 100).Select(i =>
            client.CallAsync(i % 2 == 0 ? "ping" : "plugins.list")));
        Check(replies.Select(x => (long)x!["id"]!).Distinct().Count() == 100, "unique IDs");
        Check(replies.Select((x,i) => x?["result"]?[i % 2 == 0 ? "pong" : "plugins"] != null).All(v => v), "routing");
        Check((bool?)(await client.CallAsync("missing"))?["ok"] == false, "RPC error");
    }
    Console.WriteLine("Bridge and daemon tests passed.");
}
finally { root.Delete(true); }
