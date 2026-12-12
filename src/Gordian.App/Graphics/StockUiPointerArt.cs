// src/Gordian.App/Graphics/StockUiPointerArt.cs
using System;
using Gordian.Core.Resources.Graphics;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The pointers' art, drawn in code (GordianXI's own, MIT): the mouse pointer's yellow arrow and the ring shown over a
    /// clickable menu entry, and the small bronze pointer on a keyboard selection (<see cref="Selection"/>). Retail's arrow
    /// is a Windows cursor in the client's FFXiResource.dll and its hover ring is not in any UI DAT found so far; neither
    /// is copied. These are look-alikes in the same spirit (a warm yellow arrow with a dark outline; a grey ring), not
    /// traced from retail, so they differ in shape and shading.
    /// </summary>
    public static class StockUiPointerArt
    {
        /// <summary>The arrow and the ring are this square size (RGBA, straight alpha).</summary>
        public const int Size = 32;

        /// <summary>The arrow's tip, the pointer's hotspot, in image pixels.</summary>
        public const int HotspotX = 1, HotspotY = 1;

        /// <summary>Where the ring's centre sits relative to the hotspot when drawn over an entry.</summary>
        public const float RingOffsetX = 2, RingOffsetY = 2;

        /// <summary>The ring's outer radius (image pixels), inside its dark rim.</summary>
        public const float RingOuterRadius = 5f;

        private static readonly Lazy<DecodedTexture> ArrowTexture = new(() => new DecodedTexture("gordian:pointer-arrow", Size, Size, BuildArrow()));
        private static readonly Lazy<DecodedTexture> RingTexture = new(() => new DecodedTexture("gordian:pointer-ring", Size, Size, BuildRing()));

        public static DecodedTexture Arrow => ArrowTexture.Value;
        public static DecodedTexture Ring => RingTexture.Value;

        /// <summary>The selection pointer's image size (RGBA, straight alpha); its tip is the image's top-left pixel.</summary>
        public const int SelectionWidth = 9, SelectionHeight = 12;

        private static readonly Lazy<DecodedTexture> SelectionTexture = new(() =>
            new DecodedTexture("gordian:selection-pointer", SelectionWidth, SelectionHeight, BuildSelection()));

        /// <summary>
        /// The small bronze pointer retail puts on a keyboard selection, here the selected log's top-left corner (#1083): an
        /// arrowhead about 7 x 10 px at UI scale 1 pointing up and left, dark brown (about 100, 60, 40) with its upper right
        /// edge lit pale peach (about 236, 198, 160), read off 1:1 retail captures at 1920 x 1080 (local LSB, 2026-12-11 and
        /// 2026-12-12). Not in any UI DAT searched; drawn here as a look-alike, not traced.
        /// </summary>
        public static DecodedTexture Selection => SelectionTexture.Value;

        // The selection pointer's outline, tip first (image pixels).
        private static readonly (float X, float Y)[] SelectionShape = { (0, 0), (7, 5), (4, 10) };

        // The arrow outline, tip first (image pixels): a classic pointer with a short tail.
        private static readonly (float X, float Y)[] ArrowShape =
        {
            (1, 1), (1, 16), (4.8f, 12.6f), (7.6f, 18.4f), (10.2f, 17.2f), (7.5f, 11.6f), (12.4f, 11.6f),
        };

        private static byte[] BuildArrow()
        {
            // Coverage by 4 x 4 supersampling, then a one-pixel dark outline grown around it.
            var fill = new float[Size * Size];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    int inside = 0;
                    for (int sy = 0; sy < 4; sy++)
                    {
                        for (int sx = 0; sx < 4; sx++)
                        {
                            if (Contains(ArrowShape, x + (sx + 0.5f) / 4, y + (sy + 0.5f) / 4)) inside++;
                        }
                    }
                    fill[y * Size + x] = inside / 16f;
                }
            }

            var rgba = new byte[Size * Size * 4];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    float f = fill[y * Size + x];
                    float edge = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx >= 0 && ny >= 0 && nx < Size && ny < Size) edge = Math.Max(edge, fill[ny * Size + nx]);
                        }
                    }
                    // Pale yellow at the tip warming to amber at the tail, lit from the upper left.
                    float t = Math.Clamp((x + y - 2) / 24f, 0, 1);
                    float r = 255, g = Lerp(246, 176, t), b = Lerp(168, 40, t);
                    var (outR, outG, outB) = (72f, 40f, 12f);
                    float a = Math.Max(f, edge);
                    int i = (y * Size + x) * 4;
                    if (a <= 0) continue;
                    float w = f / a; // share of fill over outline
                    rgba[i] = (byte)Lerp(outR, r, w);
                    rgba[i + 1] = (byte)Lerp(outG, g, w);
                    rgba[i + 2] = (byte)Lerp(outB, b, w);
                    rgba[i + 3] = (byte)(255 * a);
                }
            }
            return rgba;
        }

        private static byte[] BuildSelection()
        {
            var rgba = new byte[SelectionWidth * SelectionHeight * 4];
            var fill = new float[SelectionWidth * SelectionHeight];
            for (int y = 0; y < SelectionHeight; y++)
            {
                for (int x = 0; x < SelectionWidth; x++)
                {
                    int inside = 0;
                    for (int sy = 0; sy < 4; sy++)
                        for (int sx = 0; sx < 4; sx++)
                            if (Contains(SelectionShape, x + (sx + 0.5f) / 4, y + (sy + 0.5f) / 4)) inside++;
                    fill[y * SelectionWidth + x] = inside / 16f;
                }
            }
            for (int y = 0; y < SelectionHeight; y++)
            {
                for (int x = 0; x < SelectionWidth; x++)
                {
                    float f = fill[y * SelectionWidth + x], edge = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if (nx >= 0 && ny >= 0 && nx < SelectionWidth && ny < SelectionHeight) edge = Math.Max(edge, fill[ny * SelectionWidth + nx]);
                        }
                    // A faint dark edge (half opacity) around the brown body, lit pale peach along the upper right edge (the line from
                    // the tip to (7, 5)), fading over 2.5 px from it.
                    float a = Math.Max(f, edge * 0.5f);
                    if (a <= 0) continue;
                    float px = x + 0.5f, py = y + 0.5f;
                    float fromLit = MathF.Abs(5 * px - 7 * py) / MathF.Sqrt(74);
                    float lit = Math.Clamp(1 - fromLit / 2.5f, 0, 1), w = f / a;
                    int i = (y * SelectionWidth + x) * 4;
                    rgba[i] = (byte)Lerp(30, Lerp(100, 236, lit), w);
                    rgba[i + 1] = (byte)Lerp(24, Lerp(60, 198, lit), w);
                    rgba[i + 2] = (byte)Lerp(36, Lerp(40, 160, lit), w);
                    rgba[i + 3] = (byte)(255 * a);
                }
            }
            return rgba;
        }

        private static byte[] BuildRing()
        {
            // A thin grey ring (outer radius 5, inner 3.5) with a dark rim, its hollow faintly lit; centred in the image.
            const float cx = Size / 2f, cy = Size / 2f, outer = RingOuterRadius, inner = 3.5f, rimWidth = 0.75f;
            var rgba = new byte[Size * Size * 4];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    float ring = 0, rim = 0, hollow = 0;
                    for (int sy = 0; sy < 4; sy++)
                    {
                        for (int sx = 0; sx < 4; sx++)
                        {
                            float px = x + (sx + 0.5f) / 4 - cx, py = y + (sy + 0.5f) / 4 - cy;
                            float d = MathF.Sqrt(px * px + py * py);
                            if (d <= outer && d >= inner) ring++;
                            else if ((d > outer && d <= outer + rimWidth) || (d < inner && d >= inner - rimWidth)) rim++;
                            else if (d < inner - rimWidth) hollow++;
                        }
                    }
                    ring /= 16; rim /= 16; hollow /= 16;
                    float a = ring + rim + hollow * 0.35f;
                    if (a <= 0) continue;
                    // The ring shades from light at the upper left to mid grey at the lower right.
                    float shade = Lerp(236, 150, Math.Clamp((x + y - 12) / 18f, 0, 1));
                    float c = (ring * shade + rim * 48 + hollow * 0.35f * 255) / a;
                    int i = (y * Size + x) * 4;
                    rgba[i] = rgba[i + 1] = (byte)c;
                    rgba[i + 2] = (byte)Math.Min(255, c + 6);
                    rgba[i + 3] = (byte)(255 * Math.Min(1, a));
                }
            }
            return rgba;
        }

        private static bool Contains((float X, float Y)[] polygon, float x, float y)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
            {
                var (xi, yi) = polygon[i];
                var (xj, yj) = polygon[j];
                if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
            }
            return inside;
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * t;
    }
}
