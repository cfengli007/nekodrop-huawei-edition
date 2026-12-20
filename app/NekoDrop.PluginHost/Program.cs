// SPDX-License-Identifier: GPL-2.0-only
using System.Text;
using NekoDrop;

Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
try
{
    if (args.Length != 3) return 2;
    return await PluginBridgeEngine.RunSandboxAsync(args[0], args[1], args[2]);
}
catch (Exception e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
