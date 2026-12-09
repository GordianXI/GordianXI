// src/Gordian.App/Audio/PositionalPan.cs
using System;
using System.Numerics;

namespace Gordian.App.Audio
{
    /// <summary>
    /// How a positional voice is split between the ears (#875). Measured on the retail client (under Wine, on local LSB,
    /// West Sarutabaruta, 2026-12-08): a listener in first person, a caster 3 yalms away at azimuths 0-180 degrees, each
    /// chant (5032) and release (5017) matched against its decoded file per ear.
    /// <list type="bullet">
    /// <item>The far ear drops by <see cref="FarEarDecibelsPerDegree"/> for every degree the sound lies off the listener's
    /// median plane (the plane its forward and up axes span): 11 dB at 15 degrees, 27 at 30, silent from 45 on, and the
    /// two ears level again straight behind. That is DirectSound's pan range (100 dB from the centre to one side) laid
    /// linearly over 90 degrees; the slope fits Wine's DirectSound 3D, so Windows may pan more softly (not measured).</item>
    /// <item>Both ears also take a level that depends on the horizontal azimuth (<see cref="AzimuthDecibels"/>): a sound at
    /// the side is 3.2 dB louder in the near ear than one straight ahead, one behind 3.7 dB quieter in both.</item>
    /// </list>
    /// Straight ahead both ears are at unity: the level itself is the sound's volume and its distance curve
    /// (<see cref="GameAudioService.ActionSoundGain"/>, <see cref="GameAudioService.ActionSoundRange"/>).
    /// </summary>
    public static class PositionalPan
    {
        /// <summary>Far-ear attenuation per degree off the median plane (100 dB over 90 degrees, #875).</summary>
        public const float FarEarDecibelsPerDegree = 100f / 90f;

        /// <summary>
        /// Both ears' level (dB) by horizontal azimuth (degrees from straight ahead, either side), measured at 3 yalms
        /// (#875; retail under Wine, 2026-12-08). Read linearly between the points.
        /// </summary>
        public static readonly (float Degrees, float Decibels)[] AzimuthDecibels =
        {
            (0f, 0f), (8f, 0.35f), (15f, 0.5f), (30f, 0.9f), (45f, 1.4f), (60f, 2.15f), (90f, 3.2f), (135f, -1.85f), (180f, -3.7f),
        };

        /// <summary>
        /// The left and right gains of a sound in <paramref name="direction"/> (from the listener, any length; zero plays
        /// it centred) for a listener with <paramref name="right"/> and <paramref name="forward"/> axes (unit length).
        /// </summary>
        public static (float Left, float Right) Gains(Vector3 direction, Vector3 right, Vector3 forward)
        {
            float length = direction.Length();
            if (length < 1e-4f) return (1f, 1f);
            Vector3 dir = direction / length;
            float side = Math.Clamp(Vector3.Dot(dir, right), -1f, 1f);
            float near = Decibels(AzimuthDecibels, Azimuth(dir, right, forward));
            float lateral = MathF.Asin(MathF.Abs(side)) * (180f / MathF.PI);
            float nearGain = DecibelsToGain(near);
            float farGain = DecibelsToGain(near - lateral * FarEarDecibelsPerDegree);
            return side >= 0f ? (farGain, nearGain) : (nearGain, farGain);
        }

        /// <summary>
        /// The azimuth (degrees, 0 ahead, 90 at the side, 180 behind) of <paramref name="dir"/> on the horizontal plane (the
        /// height axis Y dropped from it and from the listener's axes), so the camera's pitch does not move it: a sound
        /// straight below a first-person eye (the player's own actions) counts as ahead whichever way the view tilts. A
        /// sound straight above or below, or a listener looking straight up or down, reads 0.
        /// </summary>
        private static float Azimuth(Vector3 dir, Vector3 right, Vector3 forward)
        {
            var flat = new Vector3(dir.X, 0f, dir.Z);
            var flatRight = new Vector3(right.X, 0f, right.Z);
            var flatForward = new Vector3(forward.X, 0f, forward.Z);
            if (flat.LengthSquared() < 1e-6f || flatRight.LengthSquared() < 1e-6f || flatForward.LengthSquared() < 1e-6f) return 0f;
            float x = Vector3.Dot(flat, Vector3.Normalize(flatRight));
            float z = Vector3.Dot(flat, Vector3.Normalize(flatForward));
            return x * x + z * z < 1e-6f ? 0f : MathF.Atan2(MathF.Abs(x), z) * (180f / MathF.PI);
        }

        /// <summary>The table's level at <paramref name="degrees"/>, read linearly between its points.</summary>
        private static float Decibels((float Degrees, float Decibels)[] table, float degrees)
        {
            if (degrees <= table[0].Degrees) return table[0].Decibels;
            for (int i = 1; i < table.Length; i++)
            {
                if (degrees <= table[i].Degrees)
                {
                    var (d0, v0) = table[i - 1];
                    var (d1, v1) = table[i];
                    return v0 + (v1 - v0) * (degrees - d0) / (d1 - d0);
                }
            }

            return table[^1].Decibels;
        }

        /// <summary>A level in dB as a linear gain.</summary>
        private static float DecibelsToGain(float decibels) => MathF.Pow(10f, decibels / 20f);
    }
}
