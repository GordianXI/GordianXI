// tests/Gordian.Core.Tests/Shared/EventDatBuilder.cs
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Gordian.Tests.Shared
{
    /// <summary>Synthetic zone event DATs (<c>ZoneEventScript</c>'s layout) for the parser and event VM tests. Compiled into both test projects.</summary>
    internal static class EventDatBuilder
    {
        /// <summary>Builds an event DAT from (actor, event ids, offsets, references, code) blocks as retail lays them out.</summary>
        internal static byte[] Build(params (uint Actor, ushort[] Ids, ushort[] Offsets, uint[] References, byte[] Code)[] blocks)
        {
            var blockBytes = new List<byte[]>();
            foreach (var (actor, ids, offsets, references, code) in blocks)
            {
                var b = new List<byte>();
                void U32(uint v) { var t = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(t, v); b.AddRange(t); }
                void U16(ushort v) { var t = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(t, v); b.AddRange(t); }
                U32(actor);
                U32((uint)ids.Length);
                foreach (var o in offsets) U16(o);
                foreach (var id in ids) U16(id);
                U32((uint)references.Length);
                foreach (var r in references) U32(r);
                U32((uint)code.Length);
                b.AddRange(code);
                while (b.Count % 4 != 0) b.Add(0);
                blockBytes.Add(b.ToArray());
            }
            var file = new List<byte>();
            var tmp = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(tmp, blockBytes.Count);
            file.AddRange(tmp);
            foreach (var block in blockBytes)
            {
                BinaryPrimitives.WriteInt32LittleEndian(tmp, block.Length);
                file.AddRange(tmp);
            }
            foreach (var block in blockBytes) file.AddRange(block);
            return file.ToArray();
        }
    }
}
