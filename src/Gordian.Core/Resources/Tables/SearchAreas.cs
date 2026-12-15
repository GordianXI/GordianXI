// src/Gordian.Core/Resources/Tables/SearchAreas.cs
using System;
using System.Collections.Generic;
using System.Linq;

namespace Gordian.Core.Resources.Tables
{
    /// <summary>
    /// The regions the main menu's Search &gt; Area list shows and the zones each one lists, in the order the retail client
    /// lists them (retail client on local LSB, 2026-12-14, #1260: a character with every zone visited, each region opened
    /// in turn). Regions are numbered as the client's region names list them (ROM/165/78.DAT, <c>DMsgCategory.RegionNames</c>).
    /// The order is the names list's except that West Aht Urhgan (29) and The Adoulin Islands (50) follow the four cities;
    /// Empire of Aht Urhgan (28), the four beastmen regions (42-45) and The Sacred City of Adoulin (49) are never listed: Al
    /// Zahbi and Aht Urhgan Whitegate are in West Aht Urhgan, and both Adoulin cities in The Adoulin Islands. Each region's
    /// zones are in retail's order, which is not zone id order (Ronfaure lists King Ranperre's Tomb before Bostaunieux
    /// Oubliette). The Map window groups its maps by <see cref="ZoneRegions"/>, which differs.
    /// </summary>
    public static class SearchAreas
    {
        private static readonly (int Region, int[] Zones)[] Table =
        [
            (0, [230, 231, 232, 233]),
            (1, [234, 235, 236, 237]),
            (2, [238, 239, 240, 241, 242]),
            (3, [243, 244, 245, 246]),
            (29, [48, 50, 52, 71]),
            (50, [256, 257, 258, 259, 280, 284, 283]),
            (4, [100, 101, 140, 141, 142, 190, 167]),
            (5, [103, 108, 196, 102, 193, 248]),
            (6, [104, 105, 195, 149, 150, 1, 2]),
            (7, [106, 107, 172, 143, 191, 173]),
            (8, [109, 110, 197, 147, 148]),
            (9, [115, 116, 145, 169, 192, 194]),
            (10, [118, 117, 198, 249, 213, 3, 4]),
            (11, [119, 120, 200, 151, 152, 7]),
            (12, [111, 166, 204, 9]),
            (13, [112, 161, 162, 5]),
            (14, [126, 127, 158, 157, 184]),
            (15, [121, 122, 251, 153, 154]),
            (16, [114, 125, 247, 208]),
            (17, [113, 174, 128, 212]),
            (18, [123, 250, 252, 176]),
            (19, [124, 159, 160, 205]),
            (20, [130, 177, 178]),
            (21, [185, 186, 187, 188, 134, 135, 39, 40, 41, 42, 294, 295, 296, 297]),
            (22, [11, 12]),
            (23, [26]),
            (24, [24, 25, 27, 28, 29, 30]),
            (25, [16, 18, 20, 22]),
            (26, [33, 34, 35]),
            (27, [37, 38]),
            (30, [65, 51, 68]),
            (31, [62, 61]),
            (32, [53, 79, 54, 78]),
            (33, [72, 73, 74, 75, 76, 77]),
            (34, [80, 81]),
            (35, [82, 84, 85, 86, 175]),
            (36, [87, 88, 89, 93]),
            (37, [83, 90, 91, 92, 171]),
            (38, [94, 95, 96, 129]),
            (39, [97, 98, 99, 164]),
            (40, [136]),
            (41, [137, 138, 155]),
            (46, [132, 15, 45, 215, 216, 217, 218, 253, 254]),
            (47, [182, 298, 279]),
            (48, [43, 44, 183, 287]),
            (51, [260, 261, 262, 263, 264, 265, 266, 267, 268, 269, 270, 271, 272, 273, 281]),
            (52, [274, 275, 133, 189, 276]),
            (53, [288, 289]),
            (54, [291, 292]),
        ];

        private static readonly Dictionary<int, int> RegionByZone = Table.SelectMany(r => r.Zones, (r, zone) => (zone, r.Region))
            .ToDictionary(p => p.zone, p => p.Region);

        /// <summary>The regions in the list's order.</summary>
        public static IReadOnlyList<int> Regions { get; } = Array.AsReadOnly(Table.Select(r => r.Region).ToArray());

        /// <summary>The zones a region lists, in the list's order; empty for a region the list does not show.</summary>
        public static IReadOnlyList<int> ZonesIn(int region)
        {
            foreach (var (r, zones) in Table)
            {
                if (r == region) return Array.AsReadOnly(zones);
            }
            return Array.Empty<int>();
        }

        /// <summary>The region a zone is listed under, or -1 (a ship, the Mog House's own zones, and other zones Search never lists).</summary>
        public static int RegionOf(int zone) => RegionByZone.TryGetValue(zone, out int region) ? region : -1;
    }
}
