// src/Gordian.App/Graphics/TextureSampling.cs
using System;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// How zone and entity textures are sampled (#743): the anisotropic level, how many mip levels below the base may be
    /// used, and the LOD bias. The stock UI, ImGui and the post passes keep their own samplers.
    /// </summary>
    public readonly record struct TextureSampling(int Anisotropy, int MipLevels, int LodBias)
    {
        /// <summary>The anisotropic levels Settings offers.</summary>
        public static readonly int[] AnisotropyLevels = { 1, 2, 4, 8, 16 };

        /// <summary>Today's level (4x, as before #743).</summary>
        public const int DefaultAnisotropy = 4;

        /// <summary>
        /// The highest retail mip mapping level (registry value 0000: 0 = off, 1-6 on). Retail's config tool offered 0-6
        /// until the May 2023 update made it an on/off toggle (bg-wiki Talk:Graphics; ffxiah topics 54332 and 57268;
        /// Ashita v4 configuration docs). Read here as the number of levels below the base the sampler may use.
        /// </summary>
        public const int MaxRetailMipLevel = 6;

        /// <summary>Every level of the chain (down to 1x1): the "Full" choice, beyond retail's range.</summary>
        public const int FullMipChain = 16;

        /// <summary>The default mip level (on by default, #743; see docs/rendering/viewport-and-terrain.md, Mipmaps).</summary>
        public const int DefaultMipLevels = MaxRetailMipLevel;

        /// <summary>
        /// How much of <c>log2(scale)</c> the LOD bias follows while Simple render scale is below 1.0 (#743), gentler than
        /// FSR's full <c>log2</c> (#411) because the Simple upsample does not sharpen. NeoVeldrid's sampler takes a whole
        /// number of levels, so the bias is rounded: at 0.75 it is one level sharper from a scale of 0.63 down (0.5-0.6),
        /// none above. Tunable in game.
        /// </summary>
        public const float RenderScaleBiasFactor = 0.75f;

        public static TextureSampling Default => new(DefaultAnisotropy, DefaultMipLevels, 0);

        /// <summary>An anisotropic level snapped to the nearest offered one (1, 2, 4, 8 or 16; a tie takes the higher).</summary>
        public static int SnapAnisotropy(int level)
        {
            int best = DefaultAnisotropy;
            int bestDistance = int.MaxValue;
            foreach (int offered in AnisotropyLevels)
            {
                int distance = Math.Abs(offered - level);
                if (distance <= bestDistance) // a tie takes the higher level
                {
                    best = offered;
                    bestDistance = distance;
                }
            }
            return best;
        }

        /// <summary>A mip level clamped to 0 (off) - <see cref="MaxRetailMipLevel"/>, or <see cref="FullMipChain"/>.</summary>
        public static int ClampMipLevels(int levels) => levels > MaxRetailMipLevel ? FullMipChain : Math.Max(0, levels);

        /// <summary>
        /// The LOD bias (whole levels) for a render scale: <c>RenderScaleBiasFactor * log2(scale)</c> rounded, below 1.0
        /// (negative: sharper); zero at and above 1.0 (SSAA's larger scene already picks finer mips).
        /// </summary>
        public static int LodBiasFor(float renderScale) =>
            renderScale is > 0f and < 1f ? (int)MathF.Round(RenderScaleBiasFactor * MathF.Log2(renderScale), MidpointRounding.AwayFromZero) : 0;
    }
}
