namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// The camera-distance band of a generator's Section 3 Opcode 0x48 (DoubleRangeDrawDistanceUpdater): nothing is drawn
    /// nearer than <see cref="NearStart"/>, the alpha rises to full at <see cref="NearEnd"/>, stays full to
    /// <see cref="FarStart"/> and falls to nothing at <see cref="FarEnd"/>. The distance is measured from the camera to the
    /// generator's position, plus 1.15 times the absolute X scale.
    /// Weighting referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer,
    /// ui/js/particle/ops/updaters.js DoubleRangeDrawDistanceUpdater / doubleRangeWeight, after xim).
    /// </summary>
    public readonly record struct DistanceBand(float NearStart, float NearEnd, float FarStart, float FarEnd)
    {
        /// <summary>How much of the camera distance the generator's own X scale adds (xi-model-viewer).</summary>
        public const float ScaleAllowance = 1.15f;

        /// <summary>
        /// The alpha weight at <paramref name="distance"/>, tested in order: 0 before the near start, a linear rise to the
        /// near end, 1 before the far start, a linear fall to the far end, 0 past it. A band whose far values sit below its
        /// near end (Bastok Mines' Auction House plane <c>grid</c>: 20, 100, 50, 40) therefore only rises, then stops.
        /// </summary>
        public float Weight(float distance)
        {
            if (distance < NearStart) return 0.0f;
            if (distance < NearEnd) return 1.0f - (NearEnd - distance) / (NearEnd - NearStart);
            if (distance < FarStart) return 1.0f;
            if (distance < FarEnd) return 1.0f - (distance - FarStart) / (FarEnd - FarStart);
            return 0.0f;
        }
    }
}
