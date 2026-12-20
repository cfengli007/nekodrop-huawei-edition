// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoDrop;

/// <summary>One process owner for the desktop session. Snapshot mutable WPF data
/// before enqueuing it. Save, start and stop requests must keep UI order.</summary>
internal sealed class RustDesktop : IDisposable
{
    readonly RustCoreBridge.DaemonSession _session;
    readonly object _order = new();
    Task _tail = Task.CompletedTask;
    bool _closing;
    readonly Action<string> _log;
    internal readonly string Root;
    internal readonly JsonObject Document;
    internal readonly List<TransferRecord> History;
    internal event Action<JsonObject>? Frame;

    RustDesktop(string exe, RustCoreBridge.DaemonSession session, JsonObject settings,
        List<TransferRecord> history, Action<string> log)
    {
        Root = Path.GetDirectoryName(exe)!;
        _session = session;
        Document = settings;
        History = history;
        _log = log;
    }

    internal static RustDesktop? Open(Action<string> log, string? exe = null)
    {
        exe ??= RustCoreBridge.Binary();
        if (exe is null) return null;
        var session = RustCoreBridge.DaemonSession.Start(exe);
        if (session is null) return null;
        try
        {
            using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var settings = session.CallAsync("desktop.load", ct: startup.Token).GetAwaiter().GetResult();
            var history = session.CallAsync("history.list", ct: startup.Token).GetAwaiter().GetResult();
            if (settings?["result"] is JsonObject doc && history?["result"] is JsonArray items)
                return new RustDesktop(exe, session, doc, items.Deserialize<List<TransferRecord>>() ?? [], log);
        }
        catch (Exception e) when (e is OperationCanceledException or JsonException or IOException)
        {
            log($"Rust startup: {e.Message}");
        }
        session.Dispose();
        log("Desktop RPC unavailable, no local engine will be started.");
        return null;
    }

    internal async Task ListenAsync()
    {
        await foreach (var frame in _session.Events.ReadAllAsync().ConfigureAwait(false))
            Frame?.Invoke(frame);
    }

    internal Task<bool> Request(string method, JsonObject args)
    {
        lock (_order)
        {
            if (_closing) return Task.FromResult(false);
            var previous = _tail;
            var next = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                try
                {
                    var result = await _session.CallAsync(method, args).ConfigureAwait(false);
                    if ((bool?)result?["ok"] == true) return true;
                    _log($"Rust {method}: {result?["error"] ?? "disconnected"}");
                }
                catch (Exception e) when (e is OperationCanceledException or InvalidOperationException or IOException)
                {
                    _log($"Rust {method}: {e.Message}");
                }
                return false;
            });
            _tail = next;
            return next;
        }
    }

    internal Task<bool> Save(Settings settings) => Request("desktop.save", new()
    {
        ["settings"] = JsonSerializer.SerializeToNode(settings), ["folder"] = settings.SaveFolder,
    });

    internal Task<bool> SaveHistory(IEnumerable<TransferRecord> records) => Request("history.save", new()
    {
        ["items"] = JsonSerializer.SerializeToNode(records.Take(TransferHistory.MaxEntries)),
    });

    internal Task FlushAsync() { lock (_order) return _tail; }

    public void Dispose()
    {
        lock (_order)
        {
            if (_closing) return;
            _closing = true;
        }
        _tail.Wait(TimeSpan.FromSeconds(5));
        _session.Dispose();
    }
}
