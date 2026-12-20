// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop;

/// <summary>Routing only. The daemon owns the Xiaomi Lyra worker.</summary>
public static class XiaomiLyraShareEngine
{
    public const string ProtocolName = "xiaomi-lyra";
    public static bool IsPeer(string id) => id.StartsWith("mlx:", StringComparison.Ordinal);
    public static bool IsRequest(string id) => id.StartsWith("xlyra:", StringComparison.Ordinal);
}
