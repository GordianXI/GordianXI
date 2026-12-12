// src/Gordian.App/Capture/MatroskaStreamWriter.cs
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Gordian.App.Capture
{
    /// <summary>
    /// A minimal live Matroska writer for the capture's encoder pipe (<c>docs/events/capture-mode.md</c>): one uncompressed
    /// video track (<c>V_UNCOMPRESSED</c>, 32-bit pixels named by a FourCC such as <c>BGRA</c>) and one 16-bit stereo PCM
    /// track (<c>A_PCM/INT/LIT</c>), every block with its own timestamp in microseconds. A raw pipe into ffmpeg carries no
    /// per-frame time, and the capture's video must keep each frame's present time, so the frames go in a container that
    /// does.
    /// <para>
    /// The segment's size is unknown (a stream); each block gets a cluster of its own, so a block's time never has to fit
    /// the 16-bit offset from its cluster. Element ids and layout follow the Matroska specification (RFC 9559,
    /// https://www.rfc-editor.org/rfc/rfc9559), written from scratch.
    /// </para>
    /// </summary>
    public sealed class MatroskaStreamWriter
    {
        /// <summary>Nanoseconds per timestamp unit: 1,000 makes every timestamp a microsecond count.</summary>
        public const ulong TimestampScaleNanoseconds = 1000;

        private const uint EbmlId = 0x1A45DFA3, SegmentId = 0x18538067, InfoId = 0x1549A966, TracksId = 0x1654AE6B;
        private const uint TrackEntryId = 0xAE, ClusterId = 0x1F43B675, ClusterTimestampId = 0xE7, SimpleBlockId = 0xA3;

        private readonly Stream _output;
        private readonly byte[] _blockHeader = new byte[48];

        public MatroskaStreamWriter(Stream output)
        {
            _output = output ?? throw new ArgumentNullException(nameof(output));
        }

        /// <summary>The video track's number.</summary>
        public const int VideoTrack = 1;

        /// <summary>The audio track's number.</summary>
        public const int AudioTrack = 2;

        /// <summary>
        /// Writes the EBML header, the segment start, its info and the tracks: video of <paramref name="width"/> x
        /// <paramref name="height"/> with pixels laid out as <paramref name="pixelFourCc"/>, and, when
        /// <paramref name="audioRate"/> is above 0, stereo 16-bit audio at that rate.
        /// </summary>
        public void WriteHeader(int width, int height, string pixelFourCc, int audioRate)
        {
            ArgumentNullException.ThrowIfNull(pixelFourCc);
            if (pixelFourCc.Length != 4) throw new ArgumentException("A FourCC has four characters.", nameof(pixelFourCc));
            var header = new MemoryStream();
            WriteMaster(header, EbmlId, body =>
            {
                WriteUInt(body, 0x4286, 1);
                WriteUInt(body, 0x42F7, 1);
                WriteUInt(body, 0x42F2, 4);
                WriteUInt(body, 0x42F3, 8);
                WriteString(body, 0x4282, "matroska");
                WriteUInt(body, 0x4287, 4);
                WriteUInt(body, 0x4285, 2);
            });
            WriteId(header, SegmentId);
            // Unknown size: the stream ends when the pipe closes.
            header.Write(new byte[] { 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });
            WriteMaster(header, InfoId, body =>
            {
                WriteUInt(body, 0x2AD7B1, TimestampScaleNanoseconds);
                WriteString(body, 0x4D80, "GordianXI capture");
                WriteString(body, 0x5741, "GordianXI capture");
            });
            WriteMaster(header, TracksId, tracks =>
            {
                WriteMaster(tracks, TrackEntryId, track =>
                {
                    WriteUInt(track, 0xD7, VideoTrack);
                    WriteUInt(track, 0x73C5, VideoTrack);
                    WriteUInt(track, 0x83, 1);
                    WriteUInt(track, 0x9C, 0);
                    WriteString(track, 0x86, "V_UNCOMPRESSED");
                    WriteMaster(track, 0xE0, video =>
                    {
                        WriteUInt(video, 0xB0, (ulong)width);
                        WriteUInt(video, 0xBA, (ulong)height);
                        WriteBinary(video, 0x2EB524, Encoding.ASCII.GetBytes(pixelFourCc));
                    });
                });
                if (audioRate > 0)
                {
                    WriteMaster(tracks, TrackEntryId, track =>
                    {
                        WriteUInt(track, 0xD7, AudioTrack);
                        WriteUInt(track, 0x73C5, AudioTrack);
                        WriteUInt(track, 0x83, 2);
                        WriteUInt(track, 0x9C, 0);
                        WriteString(track, 0x86, "A_PCM/INT/LIT");
                        WriteMaster(track, 0xE1, audio =>
                        {
                            WriteFloat(audio, 0xB5, audioRate);
                            WriteUInt(audio, 0x9F, 2);
                            WriteUInt(audio, 0x6264, 16);
                        });
                    });
                }
            });
            header.Position = 0;
            header.CopyTo(_output);
        }

        /// <summary>Writes one block of <paramref name="track"/> at <paramref name="timestampMicroseconds"/>, in a cluster of its own.</summary>
        public void WriteBlock(int track, long timestampMicroseconds, ReadOnlySpan<byte> data)
        {
            if (timestampMicroseconds < 0) timestampMicroseconds = 0;
            // SimpleBlock body: track number (1-byte VINT), 16-bit offset from the cluster (0), flags (keyframe).
            int blockBodySize = 4 + data.Length;
            int at = 0;
            Span<byte> head = _blockHeader;
            at += PutId(head[at..], ClusterId);
            int timestampSize = UIntSize((ulong)timestampMicroseconds);
            int timestampElement = 1 + 1 + timestampSize;
            long clusterBody = timestampElement + 1 + SizeLength(blockBodySize) + blockBodySize;
            at += PutSize(head[at..], clusterBody);
            head[at++] = (byte)ClusterTimestampId;
            at += PutSize(head[at..], timestampSize);
            at += PutUInt(head[at..], (ulong)timestampMicroseconds, timestampSize);
            head[at++] = (byte)SimpleBlockId;
            at += PutSize(head[at..], blockBodySize);
            head[at++] = (byte)(0x80 | track);
            head[at++] = 0;
            head[at++] = 0;
            head[at++] = 0x80;
            _output.Write(head[..at]);
            _output.Write(data);
        }

        /// <summary>Flushes the output.</summary>
        public void Flush() => _output.Flush();

        #region EBML

        private static void WriteMaster(Stream output, uint id, Action<Stream> body)
        {
            var inner = new MemoryStream();
            body(inner);
            WriteId(output, id);
            WriteSize(output, inner.Length);
            inner.Position = 0;
            inner.CopyTo(output);
        }

        private static void WriteUInt(Stream output, uint id, ulong value)
        {
            int size = UIntSize(value);
            Span<byte> bytes = stackalloc byte[8];
            PutUInt(bytes, value, size);
            WriteId(output, id);
            WriteSize(output, size);
            output.Write(bytes[..size]);
        }

        private static void WriteFloat(Stream output, uint id, double value)
        {
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
            WriteId(output, id);
            WriteSize(output, 8);
            output.Write(bytes);
        }

        private static void WriteString(Stream output, uint id, string value) => WriteBinary(output, id, Encoding.UTF8.GetBytes(value));

        private static void WriteBinary(Stream output, uint id, byte[] value)
        {
            WriteId(output, id);
            WriteSize(output, value.Length);
            output.Write(value);
        }

        private static void WriteId(Stream output, uint id)
        {
            Span<byte> bytes = stackalloc byte[4];
            int length = PutId(bytes, id);
            output.Write(bytes[..length]);
        }

        private static void WriteSize(Stream output, long size)
        {
            Span<byte> bytes = stackalloc byte[8];
            int length = PutSize(bytes, size);
            output.Write(bytes[..length]);
        }

        /// <summary>An element id as its bytes (the id carries its own length marker).</summary>
        private static int PutId(Span<byte> into, uint id)
        {
            int length = id > 0xFFFFFF ? 4 : id > 0xFFFF ? 3 : id > 0xFF ? 2 : 1;
            for (int i = 0; i < length; i++) into[i] = (byte)(id >> (8 * (length - 1 - i)));
            return length;
        }

        /// <summary>The bytes a size takes as a variable-length integer (all ones is reserved for "unknown").</summary>
        internal static int SizeLength(long size)
        {
            int length = 1;
            while (length < 8 && size >= (1L << (7 * length)) - 1) length++;
            return length;
        }

        /// <summary>A size as a variable-length integer: the length marker bit, then the value.</summary>
        internal static int PutSize(Span<byte> into, long size)
        {
            int length = SizeLength(size);
            ulong value = (ulong)size | (1UL << (7 * length));
            for (int i = 0; i < length; i++) into[i] = (byte)(value >> (8 * (length - 1 - i)));
            return length;
        }

        private static int UIntSize(ulong value)
        {
            int size = 1;
            while (size < 8 && value >= 1UL << (8 * size)) size++;
            return size;
        }

        private static int PutUInt(Span<byte> into, ulong value, int size)
        {
            for (int i = 0; i < size; i++) into[i] = (byte)(value >> (8 * (size - 1 - i)));
            return size;
        }

        #endregion
    }
}
