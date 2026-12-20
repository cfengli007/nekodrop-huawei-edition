// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.Json;

namespace NekoDrop;

/// <summary>
/// The OPPO Share module was called "Mutual Transmission Alliance" before v3.1.8.
/// Only its name changed: what older versions saved (the switch, default devices,
/// relay rules, the installed module) must still mean the same thing.
/// </summary>
internal static class OppoShareSelfTest
{
    internal static int Run()
    {
        var file = Path.Combine(Path.GetTempPath(), $"nekodrop-modules-{Guid.NewGuid():N}.json");
        var language = L.Code;
        try
        {
            // As v3.1.7 wrote them.
            var saved = JsonSerializer.Deserialize<Settings>("""{"MtaOn":true}""")!;
            Check(saved.MtaOn, "the saved switch");
            Check(ProtocolCatalog.Create().Single(p => p.Name == "mta2").Enabled(saved), "the saved switch starts the protocol");

            var phone = new Device { Id = "mta2:fixture", Name = "OnePlus 12", Protocol = "mta2" };
            var target = DefaultTarget.Parse("mta2\nOnePlus 12\nOnePlus 12");
            Check(target is not null && target.Matches(phone) && DefaultDevices.ProtocolBlockedReason(target, saved) == "", "a saved default device");
            var end = RelayEnd.Parse("mta2\nOnePlus 12\nOnePlus 12");
            Check(end is not null && end.Is(phone) && end.IsSender("mta2", null, "OnePlus 12"), "a saved relay rule");
            Check(MtaEngine.IsMtaPeer(phone.Id) && MtaEngine.IsMtaRequest("mta:fixture"), "device and request IDs");

            File.WriteAllText(file, """{ "modules": ["mta", "radar"] }""");
            Modules.Load(file);
            Check(Modules.Has(Modules.Mta) && !Modules.Has(Modules.LocalSend), "the installed module");
            var manifest = Modules.Manifests.Single(m => m.Id == "org.nekodrop.mta");
            Check(manifest.DisplayName.StartsWith("OPPO ", StringComparison.Ordinal), $"the module is listed as {manifest.DisplayName}");

            foreach (var code in new[] { "zh", "zh-Hant", "en", "fr", "es", "ja", "ko", "ru", "uk" })
            {
                L.Use(code);
                foreach (var key in new[] { "store.item.mta", "store.item.mta.hint", "mta.tag", "mta.on", "mta.onHint", "mta.howBody", "relay.needMta", "relay.hint" })
                {
                    var text = L.T(key);
                    Check(text.Contains("OPPO", StringComparison.Ordinal), $"{code} {key} names OPPO");
                    foreach (var wrong in new[] { "vivo", "Xiaomi", "小米", "Honor", "荣耀", "榮耀", "Alliance", "互传联盟", "互傳聯盟", "Android Share" })
                        Check(!text.Contains(wrong, StringComparison.OrdinalIgnoreCase), $"{code} {key} mentions {wrong}");
                }
                Check(DefaultTarget.ProtocolLabel("mta2") == L.T("store.item.mta") && RelayEnd.ProtocolLabel("mta2") == L.T("store.item.mta"), $"{code} one name everywhere");
            }
            Console.WriteLine("PASS OPPO Share keeps what older versions saved");
            return 0;
        }
        catch (Exception x) { Console.Error.WriteLine("FAIL " + x.Message); return 1; }
        finally
        {
            L.Use(language);
            Modules.Load(Path.Combine(AppContext.BaseDirectory, "modules.json"));
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    static void Check(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException(what);
    }
}
