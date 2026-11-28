using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using SoulsFormats;

namespace SekiroModMerger.Core.Vfs;

/// <summary>
/// Zero-UXM on-demand Vanilla file reader for Sekiro: Shadows Die Twice (1.06 GOTY).
/// Reads directly from Sekiro's installed Data1..Data5.bhd/bdt archives (read-only, zero disk unpack),
/// enabling true 3-Way merging for EMEVD, MSGBND, MSB, TalkESD, TPF, PartsBND, ANIBND/TAE, and Params
/// even when the user has never unpacked the game with UXM.
/// </summary>
public sealed class BdtVanillaProvider {
    private sealed class ArchiveIndex {
        public string SekiroDir { get; init; } = "";
        public Dictionary<uint, (string BdtPath, BHD5.FileHeader Header)> Entries { get; } = new();
        public int ArchivesLoaded { get; set; }
    }

    private static readonly ConcurrentDictionary<string, ArchiveIndex> _indexCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _loadLock = new();

    private static readonly (string Name, string PemKey)[] SekiroArchives = new[] {
        ("Data1",
@"-----BEGIN RSA PUBLIC KEY-----
MIIBCwKCAQEA92l+AWx1aV7mzt+6r00bm/qnc4b6NH3VVr/v4UxMcfzushL8jsn9
ZSP1ss95ot/quk8dOJsp0+/bvxH+C9DEezzNLSqqAGd2jq2PYosj/6FhYAKjjMlK
jNxcVPsKQug0Zby+KYsENirmEXcmA1fzltrISf6d6LKB1UFHHN9NRkLCm3idE4Pu
9852kPHbiL14EqfDCDgwm7kLeQdt3kUbcmdhu/6dvP42HGxBmAYLNFD3iAe7qLML
MFzmKKHQD2fRQK/431Z3xPK6Jp245AdR0AwUYVvnXq+/97wMX0C6UKvAZ+b/1ytD
Nu8vZt++lhJ01SjTc2A4hVPz7g1EEO5/TQIEKkj5Jw==
-----END RSA PUBLIC KEY-----"),
        ("Data2",
@"-----BEGIN RSA PUBLIC KEY-----
MIIBDAKCAQEAqhjoThWX8VwsTKTI1kjp0JBloCXhV8i99P1KPTCTDBnmhVQPdu+7
UQ5g4//eh0oqKaOUjet+0SP94QscjIIrhV91OzfIouIWgJJK/ROOP/A3sb5AlzPa
6YPcN8ODxR+esyrWhc6rHCt4qGvXVXrgh6zpZM5h5VCTSaup4qqIWm44EF3+FeYS
7faFg14rH0QEosieIIZFZmpI6SCJanlrVd+Zh13s4XcZfk0JdC2AEjxCQ2lKi3Un
WAMOcJc+8uHoMuNNo1PMpYQ6Z8Nzg5Cii7EnwbCDmuJw58tFBmbOVHZpkY93VIeF
maJXSE7ztTp0qTa05YZUsiU3g9HplkeTUwIFAP/xKZE=
-----END RSA PUBLIC KEY-----"),
        ("Data3",
@"-----BEGIN RSA PUBLIC KEY-----
MIIBDAKCAQEAx5jlgIvoHQLwSFsAwKFZbNo3fgZ89C7tj4hwiZsQVg8QnNZohXl5
S5Ep9pS2biOFsSkuZMXKmfYErh2CsdFbr7QR7kvPPianXNrkCI4xlfQwJvMmkLm9
6/JmRIUzTWp0kKJUJZJH/UIrXNn7fmk8Vmx1bQIi8bumGSl3gxeMhutv/lC9khsY
Tn0ABTJAbIbwNZ5GPXxzQZuQPXXDY52Gm+Fx7Yy1LiK/B6isIDJUN0xdgxdaXxGN
f5pPocMJjng0Ob3cjhGvdkysll/jYFnRx0La3CGmtLcXMtHheEQxzGueGDa/lkkl
AvvEXtcpKfyFQWcUheQZ8LngAh/UTJHtQwIFAOpVoU8=
-----END RSA PUBLIC KEY-----"),
        ("Data4",
@"-----BEGIN RSA PUBLIC KEY-----
MIIBCwKCAQEAq8RyArk+eqMAcxLAHUDRYV7yScNKZpKSxGmgJZQ7y6Y8f5wdrNCt
byXfmsdQECStIGlkwWjtfm8t/bRZuxxPciAYaFsWo0Ze2BB6uY6ZteNpLJn82qbL
TXATf+af3kSrvICfvJwRzbfA/PRJRkHj2gJ6Tc7g6HK7S/4TiCZirq+c/zLY3gb8
A8uIFNI4j0qxTzfoAlS7K6spZjfnhZ6l7pYFh+glz15wAbppC9Oy/u5vUacozf4v
nacbUHD47ds9EZPZDHk3LfJbioHwtUzJfyBqZmIpI33yiwImPpb96zwvQU86TaXK
sJrTmSs/48BeDsQwXuaqOg+6noETBx3pgQIEGM2Ohw==
-----END RSA PUBLIC KEY-----"),
        ("Data5",
@"-----BEGIN RSA PUBLIC KEY-----
MIIBDAKCAQEAu75/UbXwHdvu/p49TwnY7Ou6DAuZYFAtLUkw/R4nvm0HWVlRsZiB
LG3MOG6sPmK2Zc3JLBU2QK4uKazZ9VrmotM4OpYr03q2tiFnv3NfCvB1UeIJIKe3
kVhHNZIbvrwEP9a5UCnrSHD+u+Fj5MQBr4yrEitwrNVvIC4J0Ez1Ppn3+D8ff8Xg
QRP9qCVLI3X/wdQDea+B5o8PWaYEL9MKnnL1Tq4h+4PRYHcQR8/GXBTrc3x9q3cP
QRDWHbRYhIfWSP9urtagjcsmcuG+p34fp+KyWOwkil3FJqwH1KgSTbk9Tb0oBPzq
TCJKeE/wgu6hY++lBi5T3ArHZZcsbXzV6wIFAPlRTMc=
-----END RSA PUBLIC KEY-----")
    };

    /// <summary>
    /// Computes FromSoftware's exact 32-bit Sekiro/DS3 BHD5 path hash (prime 37).
    /// Expects a normalized lowercase virtual path starting with '/' (e.g. "/event/common.emevd.dcx").
    /// </summary>
    public static uint ComputePathHash(string virtualPath) {
        string norm = virtualPath.Trim().Replace('\\', '/').ToLowerInvariant();
        if (!norm.StartsWith('/')) norm = "/" + norm;
        uint hash = 0;
        unchecked {
            foreach (char c in norm) {
                hash = hash * 37u + c;
            }
        }
        return hash;
    }

    /// <summary>
    /// Returns true if the given Sekiro directory contains at least one Data1..Data5 archive pair.
    /// </summary>
    public static bool HasArchives(string? sekiroDir) {
        if (string.IsNullOrWhiteSpace(sekiroDir) || !Directory.Exists(sekiroDir)) return false;
        foreach (var (name, _) in SekiroArchives) {
            if (File.Exists(Path.Combine(sekiroDir, $"{name}.bhd")) &&
                File.Exists(Path.Combine(sekiroDir, $"{name}.bdt"))) {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Returns the number of indexed vanilla entries across Data1..Data5 for a Sekiro installation.
    /// </summary>
    public static (int ArchivesLoaded, int IndexedFiles) GetIndexStats(string? sekiroDir) {
        var idx = GetOrBuildIndex(sekiroDir);
        return idx == null ? (0, 0) : (idx.ArchivesLoaded, idx.Entries.Count);
    }

    /// <summary>
    /// Attempts to read a vanilla file on-demand directly from Sekiro's Data1..Data5.bdt archives.
    /// Returns null if the archive isn't available or the path isn't present. Never throws.
    /// </summary>
    public static byte[]? TryReadVanillaFile(string? sekiroDir, string relativePath) {
        if (string.IsNullOrWhiteSpace(sekiroDir) || string.IsNullOrWhiteSpace(relativePath)) return null;

        try {
            var idx = GetOrBuildIndex(sekiroDir);
            if (idx == null || idx.Entries.Count == 0) return null;

            string norm = relativePath.Trim().Replace('\\', '/').TrimStart('/').ToLowerInvariant();
            string[] candidates = norm.EndsWith(".dcx", StringComparison.OrdinalIgnoreCase)
                ? new[] { "/" + norm, "/" + norm[..^4] }
                : new[] { "/" + norm, "/" + norm + ".dcx" };

            foreach (var cand in candidates) {
                uint hash = ComputePathHash(cand);
                if (idx.Entries.TryGetValue(hash, out var match)) {
                    using var bdtStream = new FileStream(match.BdtPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    byte[] raw = match.Header.ReadFile(bdtStream);
                    if (raw != null && raw.Length > 0) {
                        return raw;
                    }
                }
            }
        } catch {
            // Never break merges if archive reading fails; caller gracefully falls back to bundled vanilla or 2-way
        }

        return null;
    }

    private static ArchiveIndex? GetOrBuildIndex(string? sekiroDir) {
        if (string.IsNullOrWhiteSpace(sekiroDir) || !Directory.Exists(sekiroDir)) return null;

        string fullDir;
        try {
            fullDir = Path.GetFullPath(sekiroDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        } catch {
            return null;
        }

        if (_indexCache.TryGetValue(fullDir, out var existing)) {
            return existing;
        }

        lock (_loadLock) {
            if (_indexCache.TryGetValue(fullDir, out existing)) {
                return existing;
            }

            if (!HasArchives(fullDir)) {
                return null;
            }

            var index = new ArchiveIndex { SekiroDir = fullDir };

            foreach (var (archiveName, pemKey) in SekiroArchives) {
                string bhdPath = Path.Combine(fullDir, $"{archiveName}.bhd");
                string bdtPath = Path.Combine(fullDir, $"{archiveName}.bdt");
                if (!File.Exists(bhdPath) || !File.Exists(bdtPath)) continue;

                try {
                    using var bhdStream = DecryptBhdIfNeeded(bhdPath, pemKey);
                    var bhd = BHD5.Read(bhdStream, BHD5.Game.DarkSouls3);

                    foreach (var bucket in bhd.Buckets) {
                        foreach (var header in bucket) {
                            uint hash32 = (uint)(header.FileNameHash & 0xFFFFFFFFUL);
                            index.Entries.TryAdd(hash32, (bdtPath, header));
                        }
                    }

                    index.ArchivesLoaded++;
                } catch {
                    // Skip unreadable/corrupted individual archive without failing others
                }
            }

            _indexCache[fullDir] = index;
            return index;
        }
    }

    /// <summary>
    /// Decrypts a FromSoftware RSA-2048 encrypted .bhd file into a MemoryStream using pure .NET 8 BigInteger.ModPow.
    /// If the .bhd is already plaintext ("BHD5", e.g. BootBoost/UXM), reads it directly without decryption.
    /// </summary>
    private static MemoryStream DecryptBhdIfNeeded(string bhdPath, string rsaPublicPem) {
        byte[] encrypted = File.ReadAllBytes(bhdPath);
        if (encrypted.Length >= 4 &&
            encrypted[0] == (byte)'B' &&
            encrypted[1] == (byte)'H' &&
            encrypted[2] == (byte)'D' &&
            encrypted[3] == (byte)'5') {
            return new MemoryStream(encrypted, writable: false);
        }

        using var rsa = RSA.Create();
        rsa.ImportFromPem(rsaPublicPem);
        var rsaParams = rsa.ExportParameters(false);

        BigInteger modulus = new BigInteger(rsaParams.Modulus!, isUnsigned: true, isBigEndian: true);
        BigInteger exponent = new BigInteger(rsaParams.Exponent!, isUnsigned: true, isBigEndian: true);

        int inputBlockSize = rsaParams.Modulus!.Length;   // 256 bytes for RSA-2048
        int outputBlockSize = inputBlockSize - 1;          // 255 bytes per decrypted chunk (FromSoft convention)

        var output = new MemoryStream(encrypted.Length);
        byte[] blockBuf = new byte[inputBlockSize];

        int offset = 0;
        while (offset < encrypted.Length) {
            int chunkLen = Math.Min(inputBlockSize, encrypted.Length - offset);
            if (chunkLen < inputBlockSize) {
                Array.Clear(blockBuf, 0, inputBlockSize);
                Buffer.BlockCopy(encrypted, offset, blockBuf, inputBlockSize - chunkLen, chunkLen);
            } else {
                Buffer.BlockCopy(encrypted, offset, blockBuf, 0, inputBlockSize);
            }

            BigInteger cipher = new BigInteger(blockBuf, isUnsigned: true, isBigEndian: true);
            BigInteger plain = BigInteger.ModPow(cipher, exponent, modulus);

            byte[] plainBytes = plain.ToByteArray(isUnsigned: true, isBigEndian: true);

            // Pad or slice to exact outputBlockSize (255 bytes), right-aligned (leading zero trimmed by FromSoft RSA block format)
            if (plainBytes.Length == outputBlockSize) {
                output.Write(plainBytes, 0, outputBlockSize);
            } else if (plainBytes.Length < outputBlockSize) {
                int pad = outputBlockSize - plainBytes.Length;
                for (int p = 0; p < pad; p++) output.WriteByte(0);
                output.Write(plainBytes, 0, plainBytes.Length);
            } else {
                // Skip leading byte if 256 bytes (0x00 prefix)
                int skip = plainBytes.Length - outputBlockSize;
                output.Write(plainBytes, skip, outputBlockSize);
            }

            offset += inputBlockSize;
        }

        output.Position = 0;
        return output;
    }
}
