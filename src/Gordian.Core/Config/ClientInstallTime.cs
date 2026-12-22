// src/Gordian.Core/Config/ClientInstallTime.cs
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace Gordian.Core.Config
{
    /// <summary>
    /// The install time a game folder keeps in <c>SYS/ffxiusr.sys</c>, which C2S 0x0E0 reports (#1582): 8 bytes, a
    /// little-endian Unix time and then -1. The legacy client creates the file when it is missing; GordianXI never writes
    /// to a game folder, so this only reads.
    /// File format referenced from XiPackets (https://github.com/atom0s/XiPackets, world/client/0x00E0), checked against a
    /// retail install and its packet log (2026-12-22).
    /// </summary>
    public static class ClientInstallTime
    {
        private const string FolderName = "SYS";
        private const string FileName = "ffxiusr.sys";

        // The install comes from Windows, so its casing on a case-sensitive disk is whatever the copy kept.
        private static readonly EnumerationOptions AnyCase = new() { MatchCasing = MatchCasing.CaseInsensitive };

        /// <summary>
        /// The install time in <paramref name="gameDirectory"/>, or null when the file is missing, too short or zero.
        /// Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot be read.
        /// </summary>
        public static uint? Read(string? gameDirectory)
        {
            if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory)) return null;
            string? path = Directory.EnumerateDirectories(gameDirectory, FolderName, AnyCase)
                .SelectMany(folder => Directory.EnumerateFiles(folder, FileName, AnyCase))
                .FirstOrDefault();
            if (path == null) return null;

            // The legacy client may have the file open.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> value = stackalloc byte[4];
            if (stream.ReadAtLeast(value, value.Length, throwOnEndOfStream: false) < value.Length) return null;
            uint time = BinaryPrimitives.ReadUInt32LittleEndian(value);
            return time == 0 ? null : time;
        }
    }
}
