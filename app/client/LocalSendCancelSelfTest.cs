// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop;

internal static class LocalSendCancelSelfTest
{
    public static Task<int> RunAsync()
    {
        try
        {
            Require(IncomingFileName.Sanitize(@"folder\nested/photo.jpg. ") == "photo.jpg", "Windows leaf or suffix was lost");
            Require(IncomingFileName.Sanitize("aux.txt") == "_aux.txt", "Windows device name was not replaced");
            Require(IncomingFileName.Sanitize("LPT².txt") == "_LPT².txt", "Windows superscript device name was not replaced");
            Require(IncomingFileName.Sanitize(" . ", "xiaomi-file") == "xiaomi-file", "Empty name lost the caller's fallback");
            Require(IncomingFileName.Sanitize("photo\u202Egpj.exe") == "photogpj.exe", "Bidi override kept in a name");
            const string family = "\U0001F468\u200D\U0001F469\u200D\U0001F467.jpg";
            Require(IncomingFileName.Sanitize(family) == family, "Joined emoji was split");
            Require(IncomingFileName.Sanitize("a\uD800.txt").EndsWith(".txt", StringComparison.Ordinal), "Invalid Unicode name was refused");
            var longName = IncomingFileName.Sanitize(new string('a', 194) + "\U0001F431" + new string('b', 30) + ".txt");
            Require(longName == new string('a', 194) + ".txt", "Length limit split a Unicode character or lost the extension");
            Require(IncomingFileName.Sanitize("name." + new string('a', 300)).Length <= 200, "Long extension bypassed the length limit");
            Require(LocalSendEngine.IsPeer("ls:abc") && !LocalSendEngine.IsPeer("qs:abc"), "LocalSend peer prefix routing");
            Require(LocalSendEngine.IsRequest("lsr:req") && !LocalSendEngine.IsRequest("qr:req"), "LocalSend request prefix routing");
            Console.WriteLine("PASS IncomingFileName sanitization and LocalSend routing identifiers (protocol tests run in rust/crates/nekodrop-localsend)");
            return Task.FromResult(0);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return Task.FromResult(1);
        }
    }

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
