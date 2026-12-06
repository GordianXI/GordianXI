// src/Gordian.Core/Network/Packets/ItemExtData.cs
using System;

namespace Gordian.Core.Network.Packets
{
    /// <summary>
    /// An item's 24 bytes of extra data (augments, charges and timers, a signature at 12), kept inline so a packet that
    /// carries several items needs no heap array per item. The check packet (S2C 0x0C9 mode 3) keeps the checked
    /// player's items in it (#800); the layouts are LandSandBoat's <c>Exdata</c> structs
    /// (https://github.com/LandSandBoat/server/tree/base/src/map/items/exdata).
    /// </summary>
    [System.Runtime.CompilerServices.InlineArray(Length)]
    public struct ItemExtData : IEquatable<ItemExtData>
    {
        /// <summary>The length of an item's extra data.</summary>
        public const int Length = 24;

        private byte _element0;

        /// <summary>Copies up to <see cref="Length"/> bytes of <paramref name="source"/> (the rest stay 0).</summary>
        public static ItemExtData From(ReadOnlySpan<byte> source)
        {
            var data = new ItemExtData();
            source[..Math.Min(source.Length, Length)].CopyTo(data);
            return data;
        }

        /// <summary>Byte for byte (an inline array has no field-wise equality of its own).</summary>
        public readonly bool Equals(ItemExtData other) => ((ReadOnlySpan<byte>)this).SequenceEqual(other);

        public override readonly bool Equals(object? obj) => obj is ItemExtData other && Equals(other);

        public override readonly int GetHashCode()
        {
            var hash = new HashCode();
            hash.AddBytes(this);
            return hash.ToHashCode();
        }

        public static bool operator ==(ItemExtData left, ItemExtData right) => left.Equals(right);

        public static bool operator !=(ItemExtData left, ItemExtData right) => !left.Equals(right);
    }
}
