// tests/Gordian.Core.Tests/Shared/AutoTranslateDatBuilder.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using Gordian.Core.Resources;

namespace Gordian.Tests.Shared
{
    /// <summary>
    /// Builds a synthetic English fixed-phrase dictionary in the ROM/168/25 layout <see cref="AutoTranslateCatalog"/> reads:
    /// per category a 76-byte header (key 02 02 group 00, the title at 4, count at 68, payload size at 72), then each entry's
    /// key (02 02 group index), length and NUL-terminated text. Categories are numbered from <c>firstGroup</c> in the order
    /// given, and each category's entries from <c>firstEntry</c>.
    /// </summary>
    public static class AutoTranslateDatBuilder
    {
        public static byte[] Build((string Category, string[] Labels)[] categories, int firstGroup = 1, int firstEntry = 1)
        {
            var bytes = new List<byte>();
            for (int c = 0; c < categories.Length; c++)
            {
                byte group = (byte)(firstGroup + c);
                var payload = new List<byte>();
                for (int i = 0; i < categories[c].Labels.Length; i++)
                {
                    byte[] text = Encoding.ASCII.GetBytes(categories[c].Labels[i]);
                    payload.AddRange([2, 2, group, (byte)(firstEntry + i), (byte)(text.Length + 1)]);
                    payload.AddRange(text);
                    payload.Add(0);
                }
                var header = new byte[76];
                header[0] = header[1] = 2;
                header[2] = group;
                Encoding.ASCII.GetBytes(categories[c].Category).CopyTo(header, 4);
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(68), (uint)categories[c].Labels.Length);
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(72), (uint)payload.Count);
                bytes.AddRange(header);
                bytes.AddRange(payload);
            }
            return bytes.ToArray();
        }

        public static AutoTranslateCatalog Catalog(params (string Category, string[] Labels)[] categories) =>
            AutoTranslateCatalog.Parse(Build(categories));

        /// <summary>The one-phrase dictionary the chat tests share: "Synthetic greeting!", key 0x05010202 (group 1, entry 5).</summary>
        public static AutoTranslateCatalog Fixture() => AutoTranslateCatalog.Parse(Build([("Fixture", ["Synthetic greeting!"])], firstEntry: 5));
    }
}
