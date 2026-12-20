// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop;

/// <summary>
/// LocalSend protocol v2 identifiers for desktop routing.
/// Transport, discovery, and TLS sessions run in <c>nekodrop-localsend.exe</c>
/// supervised by the Rust daemon (<see cref="RustProtocol"/>).
/// </summary>
public static class LocalSendEngine
{
    public const string ProtocolName = "localsend";
    public static bool IsPeer(string id) => id.StartsWith("ls:", StringComparison.Ordinal);
    public static bool IsRequest(string id) => id.StartsWith("lsr:", StringComparison.Ordinal);
}
