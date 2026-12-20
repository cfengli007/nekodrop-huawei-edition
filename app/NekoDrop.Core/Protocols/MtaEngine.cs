// SPDX-License-Identifier: GPL-2.0-only
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace NekoDrop;
/// <summary>UI identifiers and read-only BLE diagnostics. Only the Rust worker
/// runs the MTA protocol. ZIP helpers below are the compatibility self-test oracle.</summary>
public static class MtaEngine
{
    public const string PeerPrefix = "mta2:";
    public const string ReqPrefix = "mta:";
    static readonly Guid UuidAdv3331 = new("00003331-0000-1000-8000-008123456789");
    public static bool IsMtaPeer(string id) => id.StartsWith(PeerPrefix, StringComparison.Ordinal);
    public static bool IsMtaRequest(string id) => id.StartsWith(ReqPrefix, StringComparison.Ordinal);
    const int MinNameLength = 8;
    internal static bool NameTooShort(string computerName) => computerName.Length < MinNameLength;

    public static async Task<string> ScanDiagnosticsAsync(int seconds = 8, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"nekodrop MTA BLE Diagnostic Report ({DateTime.Now:yyyy-MM-dd HH:mm:ss})");
        sb.AppendLine("Privacy: device names and Bluetooth MAC addresses are redacted.");
        sb.AppendLine();

        var adapter = await BluetoothAdapter.GetDefaultAsync();
        if (adapter is null)
        {
            sb.AppendLine("Adapter: NONE");
            return sb.ToString();
        }
        sb.AppendLine($"Adapter: LE={adapter.IsLowEnergySupported}, Peripheral={adapter.IsPeripheralRoleSupported}, ExtAdv={adapter.IsExtendedAdvertisingSupported}, MaxAdvLen={adapter.MaxAdvertisementDataLength}");
        sb.AppendLine();

        var addrMap = new Dictionary<ulong, int>();
        var records = new ConcurrentDictionary<string, string>();
        var mtaAddresses = new ConcurrentDictionary<ulong, string>();

        var watcher = new BluetoothLEAdvertisementWatcher
        {
            ScanningMode = BluetoothLEScanningMode.Active,
            AllowExtendedAdvertisements = true,
        };
        watcher.Received += (_, e) =>
        {
            int alias;
            lock (addrMap)
            {
                if (!addrMap.TryGetValue(e.BluetoothAddress, out alias))
                    addrMap[e.BluetoothAddress] = alias = addrMap.Count + 1;
            }
            var adv = e.Advertisement;
            var parts = new List<string>();
            bool interesting = false;

            foreach (var u in adv.ServiceUuids)
            {
                var us = u.ToString();
                if (u == UuidAdv3331) { parts.Add("SvcUUID=3331(MTA-v1)"); interesting = true; mtaAddresses.TryAdd(e.BluetoothAddress, "v1-3331"); }
                else parts.Add("SvcUUID=" + (us.EndsWith("-0000-1000-8000-00805f9b34fb") ? us[4..8] : us));
            }
            foreach (var sec in adv.GetSectionsByType(0x16))
            {
                var raw = FromBuf(sec.Data);
                if (raw.Length < 2) continue;
                ushort u16 = (ushort)(raw[0] | (raw[1] << 8));
                var p = raw[2..];
                interesting = true;
                if (u16 == 0x3333)
                {
                    var id = Encoding.ASCII.GetString(p).TrimEnd('\0');
                    var fields = id.Split('-');
                    var safe3333 = fields.Length >= 2 ? $"<id:{fields[0].Length}ch>-{string.Join('-', fields.Skip(1))}" : $"len={p.Length}";
                    parts.Add($"SD[3333]({p.Length}B)={safe3333}");
                    mtaAddresses.TryAdd(e.BluetoothAddress, "v2-3333");
                }
                else if (u16 == 0x3334)
                {
                    parts.Add($"SD[3334]({p.Length}B)=<redacted-name>");
                    mtaAddresses.TryAdd(e.BluetoothAddress, "v2-3334");
                }
                else if (u16 == 0xFFFF && p.Length == 27)
                {
                    parts.Add($"SD[FFFF](27B,tail=0x{p[26]:X2})=<redacted-v1-name>");
                    mtaAddresses.TryAdd(e.BluetoothAddress, "v1-FFFF");
                }
                else if (p.Length == 6 && (u16 >> 8) <= 1)
                {
                    parts.Add($"SD[0x{u16:X4}](6B,5G={u16 >> 8},brand={u16 & 0xFF})");
                    mtaAddresses.TryAdd(e.BluetoothAddress, "v1-01XX");
                }
                else
                {
                    parts.Add($"SD[0x{u16:X4}]({p.Length}B,head={Convert.ToHexString(p.Take(Math.Min(4, p.Length)).ToArray())})");
                }
            }
            foreach (var m in adv.ManufacturerData)
            {
                var d = FromBuf(m.Data);
                // Record known phone vendor company IDs (Xiaomi 0x038F, Huawei 0x027D, OPPO 0x079A, Samsung 0x0075, Google 0x00E0, Apple 0x004C, vivo/Honor)
                if (m.CompanyId is 0x038F or 0x027D or 0x079A or 0x0075 or 0x00E0 or 0x004C or 0x0528 or 0x0664)
                {
                    interesting = true;
                    parts.Add($"Mfg[0x{m.CompanyId:X4}]({d.Length}B,head={Convert.ToHexString(d.Take(Math.Min(4, d.Length)).ToArray())})");
                }
            }
            if (!interesting) return;
            var key = $"dev#{alias}:{e.AdvertisementType}:{string.Join("|", parts)}";
            records.TryAdd(key, $"dev#{alias,-3} RSSI={e.RawSignalStrengthInDBm,4} {e.AdvertisementType,-22} | {string.Join(" ; ", parts)}");
        };

        watcher.Start();
        try { await Task.Delay(TimeSpan.FromSeconds(seconds), ct); }
        finally { watcher.Stop(); }

        sb.AppendLine($"--- Captured Advertisements ({records.Count}) ---");
        foreach (var line in records.Values.OrderBy(x => x)) sb.AppendLine(line);

        // Read-only GATT service enumeration on MTA-like peers (at most 3 devices, 4s each)
        sb.AppendLine();
        sb.AppendLine("--- Read-only GATT Service UUIDs (MTA candidates) ---");
        foreach (var (addr, tag) in mtaAddresses.Take(3))
        {
            var alias = addrMap.GetValueOrDefault(addr);
            try
            {
                using var dev = await BluetoothLEDevice.FromBluetoothAddressAsync(addr).AsTask().WaitAsync(TimeSpan.FromSeconds(4), ct);
                if (dev is null) continue;
                var svcs = await dev.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask().WaitAsync(TimeSpan.FromSeconds(4), ct);
                sb.AppendLine($"dev#{alias} ({tag}): status={svcs.Status}, services={svcs.Services.Count}");
                foreach (var svc in svcs.Services)
                {
                    var su = svc.Uuid.ToString();
                    var shortSvc = su.EndsWith("-0000-1000-8000-00805f9b34fb") ? su[4..8] : su;
                    var chs = await svc.GetCharacteristicsAsync(BluetoothCacheMode.Uncached).AsTask().WaitAsync(TimeSpan.FromSeconds(3), ct);
                    var chList = string.Join(", ", chs.Characteristics.Select(c =>
                    {
                        var cu = c.Uuid.ToString();
                        var sc = cu.EndsWith("-0000-1000-8000-00805f9b34fb") ? cu[4..8] : cu[..8];
                        return $"{sc}({c.CharacteristicProperties})";
                    }));
                    sb.AppendLine($"  svc {shortSvc}: {chList}");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"dev#{alias} ({tag}): gatt probe skipped ({ex.GetType().Name})");
            }
        }

        return sb.ToString();
    }

    static byte[] FromBuf(IBuffer buf)
    {
        var bytes = new byte[buf.Length];
        DataReader.FromBuffer(buf).ReadBytes(bytes);
        return bytes;
    }


    // Reference-only helpers for MtaReceiveSelfTest and FileTimestampsSelfTest.
    /// <summary>
    /// While a phone is visible to Quick Share, its Bluetooth name is Quick Share's
    /// endpoint record in base64 (#394: "I1hNSlf8n14AAAA..."). Returns the name inside it,
    /// or the text unchanged when it is an ordinary name.
    /// </summary>
    internal static string PlainName(string name)
    {
        // version, endpoint id (4), service hash (3), 7 reserved, info length; then the
        // info: flags, 16 bytes of salt and key, name length, name.
        const int info = 16, nameAt = info + 18;
        if (name.Length < 46) return name;
        var b64 = name.Replace('-', '+').Replace('_', '/').TrimEnd('=');
        var raw = new byte[name.Length];
        if (!Convert.TryFromBase64String(b64.PadRight((b64.Length + 3) / 4 * 4, '='), raw, out var n) ||
            n <= nameAt || raw[5] != 0xFC || raw[6] != 0x9F || raw[7] != 0x5E) return name;
        int length = raw[nameAt - 1];
        if (length == 0 || nameAt + length > n) return name;
        var plain = Encoding.UTF8.GetString(raw, nameAt, length).Trim();
        return plain.Length == 0 || plain.Any(c => char.IsControl(c) || c == '\uFFFD') ? name : plain;
    }
    internal static Uri? TryBuildThumbnailUri(string host, int port, string? thumbPath)
    {
        if (string.IsNullOrEmpty(host) || port is <= 0 or > 65535 || string.IsNullOrEmpty(thumbPath)) return null;
        if (!thumbPath.StartsWith('/') || thumbPath.StartsWith("//", StringComparison.Ordinal)) return null;
        foreach (var ch in thumbPath)
            if (ch is '@' or '\\' or '\r' or '\n' or '\0' || char.IsControl(ch)) return null;
        if (!Uri.TryCreate($"https://{host}:{port}", UriKind.Absolute, out var baseUri)) return null;
        if (!Uri.TryCreate(baseUri, thumbPath, out var fullUri)) return null;
        if (!string.Equals(fullUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.Equals(fullUri.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase)) return null;
        if (fullUri.Port != baseUri.Port || !string.IsNullOrEmpty(fullUri.UserInfo)) return null;
        return fullUri;
    }
    static string PublishZipEntry(string part, string dir, string name, CancellationToken ct)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var candidate = name;
        for (int suffix = 1; ; suffix++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                File.Move(part, Path.Combine(dir, candidate), overwrite: false);
                return candidate;
            }
            // ERROR_FILE_EXISTS / ERROR_ALREADY_EXISTS. Another transfer can
            // acquire the name between attempts. Other errors fail this entry.
            catch (IOException e) when (e.HResult is unchecked((int)0x80070050) or unchecked((int)0x800700B7))
            {
                candidate = suffix < 10000 ? $"{stem} ({suffix}){ext}" : $"{stem}_{Guid.NewGuid():N}{ext}";
            }
        }
    }

    // A cancelled download must not leave a partial file under its final name.
    // Stage beside the destination so publication is a same-volume rename.
    internal static async Task<string> SaveZipEntryAsync(string dir, string name, long size,
        Func<Stream, Task> write, CancellationToken ct)
    {
        var part = Path.Combine(dir, $".nekodrop-mta-{Guid.NewGuid():N}.part");
        var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            await using (output)
            {
                await write(output);
                if (output.Length != size) throw new EndOfStreamException("Incomplete ZIP entry");
            }
            return PublishZipEntry(part, dir, IncomingFileName.Sanitize(name), ct);
        }
        catch
        {
            try { File.Delete(part); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    // Minimal pure-BCL HTTP/1.1 request parser (zero ASP.NET Core dependency)
    internal static async Task<(List<string>? Saved, byte[] Prefix)> TryStreamUnpackStoredZipAsync(
        Stream src, string saveDir, Action<long> onBytes, CancellationToken ct,
        Dictionary<string, FileTimestampSet>? timestamps = null)
    {
        var hdr = new byte[30];
        int got = await ReadExactOrPartialAsync(src, hdr, ct);
        if (got < 30) return (null, hdr[..got]);

        uint sig = BitConverter.ToUInt32(hdr, 0);
        ushort flags = BitConverter.ToUInt16(hdr, 6);
        ushort method = BitConverter.ToUInt16(hdr, 8);
        if (sig != 0x04034b50u || method != 0 || (flags & 0x08) != 0)
            return (null, hdr);

        // First entry is STORED with known size! Stream-unpack entries directly.
        var saved = new List<string>();
        var buf = ArrayPool<byte>.Shared.Rent(512 * 1024);
        try
        {
            onBytes(30);
            while (true)
            {
                ushort dosTime = BitConverter.ToUInt16(hdr, 10);
                ushort dosDate = BitConverter.ToUInt16(hdr, 12);
                uint comp32 = BitConverter.ToUInt32(hdr, 18);
                uint uncomp32 = BitConverter.ToUInt32(hdr, 22);
                ushort nameLen = BitConverter.ToUInt16(hdr, 26);
                ushort extraLen = BitConverter.ToUInt16(hdr, 28);

                var nameBytes = new byte[nameLen];
                if (nameLen > 0)
                {
                    if (await ReadExactOrPartialAsync(src, nameBytes, ct) != nameLen)
                        throw new EndOfStreamException("Truncated ZIP filename");
                    onBytes(nameLen);
                }

                long entrySize = uncomp32;
                byte[] extra = [];
                if (extraLen > 0)
                {
                    extra = new byte[extraLen];
                    if (await ReadExactOrPartialAsync(src, extra, ct) != extraLen)
                        throw new EndOfStreamException("Truncated ZIP extra field");
                    onBytes(extraLen);
                    if (uncomp32 == 0xFFFFFFFFu || comp32 == 0xFFFFFFFFu)
                        entrySize = ParseZip64UncompressedSize(extra);
                }

                var entryTimes = FileTimestamps.ParseZipHeaderTimestamps(dosTime, dosDate, extra);
                var rawName = Encoding.UTF8.GetString(nameBytes);
                bool isDir = rawName.EndsWith('/') || rawName.EndsWith('\\');
                async Task CopyEntryAsync(Stream output)
                {
                    long rem = entrySize;
                    while (rem > 0)
                    {
                        int want = (int)Math.Min(buf.Length, rem);
                        int n = await src.ReadAsync(buf.AsMemory(0, want), ct);
                        if (n == 0) throw new EndOfStreamException("Truncated ZIP entry body");
                        await output.WriteAsync(buf.AsMemory(0, n), ct);
                        rem -= n;
                        onBytes(n);
                    }
                }
                if (!isDir && !string.IsNullOrEmpty(rawName))
                {
                    var savedName = await SaveZipEntryAsync(saveDir, rawName, entrySize, CopyEntryAsync, ct);
                    saved.Add(savedName);
                    if (entryTimes.HasAny && timestamps is not null) timestamps[savedName] = entryTimes;
                }
                else
                    await CopyEntryAsync(Stream.Null);

                // Read next signature (4 bytes)
                int sigGot = await ReadExactOrPartialAsync(src, hdr.AsMemory(0, 4), ct);
                if (sigGot < 4) break;
                onBytes(sigGot);
                uint nextSig = BitConverter.ToUInt32(hdr, 0);
                if (nextSig == 0x02014b50u || nextSig == 0x06054b50u)
                {
                    // Drain central directory + EOCD so server finishes cleanly
                    int drain;
                    while ((drain = await src.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0) onBytes(drain);
                    break;
                }
                if (nextSig != 0x04034b50u)
                    throw new InvalidDataException($"Unexpected ZIP signature 0x{nextSig:X8}");

                if (await ReadExactOrPartialAsync(src, hdr.AsMemory(4, 26), ct) != 26)
                    throw new EndOfStreamException("Truncated next ZIP header");
                onBytes(26);
                ushort nFlags = BitConverter.ToUInt16(hdr, 6);
                ushort nMethod = BitConverter.ToUInt16(hdr, 8);
                if (nMethod != 0 || (nFlags & 0x08) != 0)
                    throw new NotSupportedException("Mixed compressed entry in STORED stream");
            }
            return (saved, []);
        }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    static async Task<int> ReadExactOrPartialAsync(Stream s, Memory<byte> dst, CancellationToken ct)
    {
        int total = 0;
        while (total < dst.Length)
        {
            int n = await s.ReadAsync(dst[total..], ct);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    static long ParseZip64UncompressedSize(byte[] extra)
    {
        int i = 0;
        while (i + 4 <= extra.Length)
        {
            ushort id = BitConverter.ToUInt16(extra, i);
            ushort sz = BitConverter.ToUInt16(extra, i + 2);
            i += 4;
            if (id == 0x0001 && sz >= 8 && i + 8 <= extra.Length)
                return (long)BitConverter.ToUInt64(extra, i);
            i += sz;
        }
        throw new InvalidDataException("Missing ZIP64 size");
    }

    // Zero-temp-file streaming ZIP_STORED writer (100% compatible with Java ZipInputStream & ZIP64)
    internal sealed class ZipStoredPlan
    {
        sealed record Entry(FileInfo File, byte[] NameUtf8, uint Crc32, long Length, long LocalOffset, bool NeedZip64, bool PreserveTimestamps);

        readonly List<Entry> _entries;
        readonly long _cdOffset;
        readonly long _cdSize;
        readonly bool _needZip64Eocd;
        public long TotalZipSize { get; }

        ZipStoredPlan(List<Entry> entries, long cdOffset, long cdSize, bool needZip64Eocd, long totalZipSize)
        {
            _entries = entries;
            _cdOffset = cdOffset;
            _cdSize = cdSize;
            _needZip64Eocd = needZip64Eocd;
            TotalZipSize = totalZipSize;
        }

        public static ZipStoredPlan Build(List<FileInfo> files, CancellationToken ct, bool preserveTimestamps = true)
        {
            var entries = new List<Entry>(files.Count);
            long offset = 0;
            int ntfsExtra = preserveTimestamps ? FileTimestamps.ZipNtfsExtraTotalBytes : 0;
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                var nameBytes = Encoding.UTF8.GetBytes(f.Name);
                var len = f.Length;
                var crc = ComputeCrc32(f.FullName, ct);
                bool need64 = len >= 0xFFFFFFFFL || offset >= 0xFFFFFFFFL;
                entries.Add(new Entry(f, nameBytes, crc, len, offset, need64, preserveTimestamps));
                offset += 30 + nameBytes.Length + (need64 ? 20 : 0) + ntfsExtra + len;
            }
            long cdOffset = offset;
            long cdSize = 0;
            foreach (var e in entries)
                cdSize += 46 + e.NameUtf8.Length + (e.NeedZip64 ? 28 : 0) + (e.PreserveTimestamps ? FileTimestamps.ZipNtfsExtraTotalBytes : 0);
            bool needZip64Eocd = cdOffset >= 0xFFFFFFFFL || cdSize >= 0xFFFFFFFFL || entries.Count >= 0xFFFF;
            long total = cdOffset + cdSize + (needZip64Eocd ? 56 + 20 : 0) + 22;
            return new ZipStoredPlan(entries, cdOffset, cdSize, needZip64Eocd, total);
        }

        public async Task StreamToAsync(Stream dst, Action<long, long> onProgress, CancellationToken ct)
        {
            long sentPayload = 0;
            long totalPayload = _entries.Sum(e => e.Length);
            const int ChunkSize = 256 * 1024;
            var bufA = ArrayPool<byte>.Shared.Rent(ChunkSize);
            var bufB = ArrayPool<byte>.Shared.Rent(ChunkSize);
            try
            {
                foreach (var e in _entries)
                {
                    await WriteLocalHeaderAsync(dst, e, ct);
                    await using var fs = new FileStream(e.File.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    long rem = e.Length;
                    if (rem <= 0) continue;

                    // Double-buffered async read-ahead overlapped with TLS/TCP write
                    int firstRead = await fs.ReadAsync(bufA.AsMemory(0, (int)Math.Min(ChunkSize, rem)), ct);
                    if (firstRead == 0) throw new IOException("File shrank during transfer");
                    rem -= firstRead;
                    var curBuf = bufA;
                    var nxtBuf = bufB;
                    int curLen = firstRead;

                    while (curLen > 0)
                    {
                        Task<int>? readTask = rem > 0
                            ? fs.ReadAsync(nxtBuf.AsMemory(0, (int)Math.Min(ChunkSize, rem)), ct).AsTask()
                            : null;

                        await dst.WriteAsync(curBuf.AsMemory(0, curLen), ct);
                        sentPayload += curLen;
                        onProgress(sentPayload, totalPayload);

                        if (readTask is null) break;
                        int nextLen = await readTask;
                        if (nextLen == 0) throw new IOException("File shrank during transfer");
                        rem -= nextLen;
                        (curBuf, nxtBuf) = (nxtBuf, curBuf);
                        curLen = nextLen;
                    }
                }
                foreach (var e in _entries) await WriteCentralHeaderAsync(dst, e, ct);
                await WriteEocdAsync(dst, ct);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(bufA);
                ArrayPool<byte>.Shared.Return(bufB);
            }
        }

        static async Task WriteLocalHeaderAsync(Stream dst, Entry e, CancellationToken ct)
        {
            var (dosTime, dosDate) = e.PreserveTimestamps
                ? FileTimestamps.ToDosDateTime(e.File.LastWriteTime)
                : ((ushort)0, (ushort)0x0021);
            ushort extraBytes = (ushort)((e.NeedZip64 ? 20 : 0) + (e.PreserveTimestamps ? FileTimestamps.ZipNtfsExtraTotalBytes : 0));
            using var ms = new MemoryStream(100 + e.NameUtf8.Length);
            using var bw = new BinaryWriter(ms);
            bw.Write(0x04034b50u);
            bw.Write((ushort)(e.NeedZip64 ? 45 : 20));
            bw.Write((ushort)0x0800); // UTF-8
            bw.Write((ushort)0);      // STORED
            bw.Write(dosTime);
            bw.Write(dosDate);
            bw.Write(e.Crc32);
            bw.Write(e.NeedZip64 ? 0xFFFFFFFFu : (uint)e.Length);
            bw.Write(e.NeedZip64 ? 0xFFFFFFFFu : (uint)e.Length);
            bw.Write((ushort)e.NameUtf8.Length);
            bw.Write(extraBytes);
            bw.Write(e.NameUtf8);
            if (e.NeedZip64)
            {
                bw.Write((ushort)0x0001);
                bw.Write((ushort)16);
                bw.Write((ulong)e.Length);
                bw.Write((ulong)e.Length);
            }
            if (e.PreserveTimestamps) FileTimestamps.WriteZipNtfsExtraField(bw, e.File);
            bw.Flush();
            await dst.WriteAsync(ms.ToArray(), ct);
        }

        static async Task WriteCentralHeaderAsync(Stream dst, Entry e, CancellationToken ct)
        {
            var (dosTime, dosDate) = e.PreserveTimestamps
                ? FileTimestamps.ToDosDateTime(e.File.LastWriteTime)
                : ((ushort)0, (ushort)0x0021);
            ushort extraBytes = (ushort)((e.NeedZip64 ? 28 : 0) + (e.PreserveTimestamps ? FileTimestamps.ZipNtfsExtraTotalBytes : 0));
            using var ms = new MemoryStream(116 + e.NameUtf8.Length);
            using var bw = new BinaryWriter(ms);
            bw.Write(0x02014b50u);
            bw.Write((ushort)(e.NeedZip64 ? 45 : 20));
            bw.Write((ushort)(e.NeedZip64 ? 45 : 20));
            bw.Write((ushort)0x0800);
            bw.Write((ushort)0);
            bw.Write(dosTime);
            bw.Write(dosDate);
            bw.Write(e.Crc32);
            bw.Write(e.NeedZip64 ? 0xFFFFFFFFu : (uint)e.Length);
            bw.Write(e.NeedZip64 ? 0xFFFFFFFFu : (uint)e.Length);
            bw.Write((ushort)e.NameUtf8.Length);
            bw.Write(extraBytes);
            bw.Write((ushort)0);
            bw.Write((ushort)0);
            bw.Write((ushort)0);
            bw.Write(0u);
            bw.Write(e.NeedZip64 ? 0xFFFFFFFFu : (uint)e.LocalOffset);
            bw.Write(e.NameUtf8);
            if (e.NeedZip64)
            {
                bw.Write((ushort)0x0001);
                bw.Write((ushort)24);
                bw.Write((ulong)e.Length);
                bw.Write((ulong)e.Length);
                bw.Write((ulong)e.LocalOffset);
            }
            if (e.PreserveTimestamps) FileTimestamps.WriteZipNtfsExtraField(bw, e.File);
            bw.Flush();
            await dst.WriteAsync(ms.ToArray(), ct);
        }

        async Task WriteEocdAsync(Stream dst, CancellationToken ct)
        {
            using var ms = new MemoryStream(128);
            using var bw = new BinaryWriter(ms);
            if (_needZip64Eocd)
            {
                long z64Offset = _cdOffset + _cdSize;
                bw.Write(0x06064b50u);
                bw.Write(44ul);
                bw.Write((ushort)45);
                bw.Write((ushort)45);
                bw.Write(0u);
                bw.Write(0u);
                bw.Write((ulong)_entries.Count);
                bw.Write((ulong)_entries.Count);
                bw.Write((ulong)_cdSize);
                bw.Write((ulong)_cdOffset);
                // ZIP64 EOCD Locator
                bw.Write(0x07064b50u);
                bw.Write(0u);
                bw.Write((ulong)z64Offset);
                bw.Write(1u);
            }
            bw.Write(0x06054b50u);
            bw.Write((ushort)0);
            bw.Write((ushort)0);
            bw.Write((ushort)Math.Min(_entries.Count, 0xFFFF));
            bw.Write((ushort)Math.Min(_entries.Count, 0xFFFF));
            bw.Write(_needZip64Eocd ? 0xFFFFFFFFu : (uint)_cdSize);
            bw.Write(_needZip64Eocd ? 0xFFFFFFFFu : (uint)_cdOffset);
            bw.Write((ushort)0);
            bw.Flush();
            await dst.WriteAsync(ms.ToArray(), ct);
        }

        // Slicing-by-8 CRC32 tables (~6-8x faster than byte-by-byte table lookup, zero external dependencies)
        static readonly uint[][] CrcTables = BuildSlicingTables();
        static uint[][] BuildSlicingTables()
        {
            var t = new uint[8][];
            for (int k = 0; k < 8; k++) t[k] = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int b = 0; b < 8; b++) c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                t[0][i] = c;
            }
            for (int k = 1; k < 8; k++)
                for (int i = 0; i < 256; i++)
                    t[k][i] = (t[k - 1][i] >> 8) ^ t[0][t[k - 1][i] & 0xFF];
            return t;
        }

        static uint ComputeCrc32(string path, CancellationToken ct)
        {
            uint crc = 0xFFFFFFFFu;
            var t0 = CrcTables[0]; var t1 = CrcTables[1]; var t2 = CrcTables[2]; var t3 = CrcTables[3];
            var t4 = CrcTables[4]; var t5 = CrcTables[5]; var t6 = CrcTables[6]; var t7 = CrcTables[7];
            var buf = ArrayPool<byte>.Shared.Rent(1024 * 1024);
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024, FileOptions.SequentialScan);
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    int i = 0;
                    int limit = n - 7;
                    while (i < limit)
                    {
                        uint one = crc ^ (uint)(buf[i] | (buf[i + 1] << 8) | (buf[i + 2] << 16) | (buf[i + 3] << 24));
                        uint two = (uint)(buf[i + 4] | (buf[i + 5] << 8) | (buf[i + 6] << 16) | (buf[i + 7] << 24));
                        crc = t7[one & 0xFF] ^ t6[(one >> 8) & 0xFF] ^ t5[(one >> 16) & 0xFF] ^ t4[one >> 24]
                            ^ t3[two & 0xFF] ^ t2[(two >> 8) & 0xFF] ^ t1[(two >> 16) & 0xFF] ^ t0[two >> 24];
                        i += 8;
                    }
                    while (i < n)
                    {
                        crc = t0[(crc ^ buf[i]) & 0xFF] ^ (crc >> 8);
                        i++;
                    }
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buf); }
            return ~crc;
        }
    }
}
