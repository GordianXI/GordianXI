// src/Gordian.Core/Resources/Graphics/ZoneEnvironmentData.cs
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// Represents one elevation slice of the FFXI sky dome.
    /// Elevation is normalized (0.0 at the horizon, 1.0 at the celestial zenith).
    /// </summary>
    public readonly record struct SkySlice(Vector4 Color, float Elevation);

    /// <summary>
    /// Decoded time-of-day lighting, fog, and sky dome keyframe from FFXI DAT Section 0x2F.
    /// Protocol and binary chunk layout referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer).
    /// </summary>
    public sealed class EnvironmentKeyframe
    {
        /// <summary>
        /// Time of day hour (0 to 23).
        /// </summary>
        public int Hour { get; set; } = 12;

        /// <summary>
        /// Indicates whether this environment applies to an indoor or cave area (no celestial skybox).
        /// </summary>
        public bool Indoors { get; set; }

        /// <summary>
        /// Background clear color (RGBA).
        /// </summary>
        public Vector4 ClearColor { get; set; } = new(0.55f, 0.65f, 0.75f, 1.0f);

        /// <summary>
        /// Maximum view/draw distance for terrain and objects (in yalms).
        /// </summary>
        public float DrawDistance { get; set; } = 300.0f;

        /// <summary>
        /// Number of radial spokes in the sky dome tessellation.
        /// </summary>
        public ushort Spokes { get; set; } = 16;

        /// <summary>
        /// Radius of the sky dome (in yalms).
        /// </summary>
        public float Radius { get; set; } = 1000.0f;

        // Terrain Light Config
        public Vector4 TerrainSunColor { get; set; } = Vector4.One;
        public Vector4 TerrainMoonColor { get; set; } = Vector4.Zero;
        public Vector4 TerrainAmbientColor { get; set; } = new(0.35f, 0.38f, 0.45f, 1.0f);
        public Vector4 TerrainFogColor { get; set; } = new(0.55f, 0.65f, 0.75f, 1.0f);
        public float TerrainFogStart { get; set; } = 40.0f;
        public float TerrainFogEnd { get; set; } = 250.0f;
        public float TerrainDiffuseMult { get; set; } = 1.0f;

        // Model Light Config
        public Vector4 ModelSunColor { get; set; } = Vector4.One;
        public Vector4 ModelMoonColor { get; set; } = Vector4.Zero;
        public Vector4 ModelAmbientColor { get; set; } = new(0.35f, 0.38f, 0.45f, 1.0f);
        public Vector4 ModelFogColor { get; set; } = new(0.55f, 0.65f, 0.75f, 1.0f);
        public float ModelFogStart { get; set; } = 40.0f;
        public float ModelFogEnd { get; set; } = 250.0f;
        public float ModelDiffuseMult { get; set; } = 1.0f;

        /// <summary>
        /// Elevation slices (up to 8) defining the celestial sky gradient from horizon to zenith.
        /// </summary>
        public List<SkySlice> Slices { get; } = new();

        /// <summary>
        /// Blends two keyframes component by component: <paramref name="t"/> 0 gives <paramref name="a"/>, 1 gives
        /// <paramref name="b"/>. Used between a weather's time-of-day keyframes and across a weather change.
        /// Interpolation as xim's computeInterpolatedEnvResource, referenced from xi-model-viewer
        /// (https://github.com/vekien/xi-model-viewer, ui/js/environment.js resolveEnvironment / lerpEnv).
        /// </summary>
        /// <param name="into">
        /// A keyframe to write the blend to (not <paramref name="a"/> or <paramref name="b"/>), reused frame to frame so a blend
        /// allocates nothing (#724); null makes a new one.
        /// </param>
        public static EnvironmentKeyframe Lerp(EnvironmentKeyframe a, EnvironmentKeyframe b, float t, int hour, EnvironmentKeyframe? into = null)
        {
            var result = into ?? new EnvironmentKeyframe();
            result.Hour = hour;
            result.Indoors = a.Indoors;
            result.ClearColor = Vector4.Lerp(a.ClearColor, b.ClearColor, t);
            result.DrawDistance = MathF.Max(10f, float.Lerp(a.DrawDistance, b.DrawDistance, t));
            result.Spokes = a.Spokes > 0 ? a.Spokes : (ushort)16;
            result.Radius = float.Lerp(a.Radius, b.Radius, t);

            result.TerrainSunColor = Vector4.Lerp(a.TerrainSunColor, b.TerrainSunColor, t);
            result.TerrainMoonColor = Vector4.Lerp(a.TerrainMoonColor, b.TerrainMoonColor, t);
            result.TerrainAmbientColor = Vector4.Lerp(a.TerrainAmbientColor, b.TerrainAmbientColor, t);
            result.TerrainFogColor = Vector4.Lerp(a.TerrainFogColor, b.TerrainFogColor, t);
            result.TerrainFogStart = float.Lerp(a.TerrainFogStart, b.TerrainFogStart, t);
            result.TerrainFogEnd = float.Lerp(a.TerrainFogEnd, b.TerrainFogEnd, t);
            result.TerrainDiffuseMult = float.Lerp(a.TerrainDiffuseMult, b.TerrainDiffuseMult, t);

            result.ModelSunColor = Vector4.Lerp(a.ModelSunColor, b.ModelSunColor, t);
            result.ModelMoonColor = Vector4.Lerp(a.ModelMoonColor, b.ModelMoonColor, t);
            result.ModelAmbientColor = Vector4.Lerp(a.ModelAmbientColor, b.ModelAmbientColor, t);
            result.ModelFogColor = Vector4.Lerp(a.ModelFogColor, b.ModelFogColor, t);
            result.ModelFogStart = float.Lerp(a.ModelFogStart, b.ModelFogStart, t);
            result.ModelFogEnd = float.Lerp(a.ModelFogEnd, b.ModelFogEnd, t);
            result.ModelDiffuseMult = float.Lerp(a.ModelDiffuseMult, b.ModelDiffuseMult, t);

            // Interpolate sky slices
            result.Slices.Clear();
            int sliceCount = Math.Min(a.Slices.Count, b.Slices.Count);
            for (int i = 0; i < sliceCount; i++)
            {
                var s0 = a.Slices[i];
                var s1 = b.Slices[i];
                var c = Vector4.Lerp(s0.Color, s1.Color, t);
                var elev = float.Lerp(s0.Elevation, s1.Elevation, t);
                result.Slices.Add(new SkySlice(c, elev));
            }

            return result;
        }
    }

    /// <summary>
    /// Container holding all decoded Section 0x2F environment keyframes for a zone, grouped by weather.
    /// Provides smooth time-of-day interpolation.
    /// </summary>
    public sealed class ZoneEnvironmentData
    {
        private readonly Dictionary<string, List<EnvironmentKeyframe>> _weatherKeyframes =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, KeyFrameCurve> _keyFrameCurves =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ParticleGeneratorDefinition> _particleGenerators =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly List<WeatherSkyLayer> _weatherSkyLayers = new();
        private readonly HashSet<string> _effectWeathers = new(StringComparer.OrdinalIgnoreCase);
        private HashSet<string>? _skyWeathers;

        public IReadOnlyDictionary<string, List<EnvironmentKeyframe>> WeatherKeyframes => _weatherKeyframes;
        public IReadOnlyDictionary<string, KeyFrameCurve> KeyFrameCurves => _keyFrameCurves;
        public IReadOnlyDictionary<string, ParticleGeneratorDefinition> ParticleGenerators => _particleGenerators;
        public IReadOnlyList<WeatherSkyLayer> WeatherSkyLayers => _weatherSkyLayers;

        /// <summary>
        /// Continuous horizontal (U) and vertical (V) drift velocity for zone water surfaces (rivers, ocean plane).
        /// Extracted from Section 0x05 water generators (e.g. umi, shi, sea) or default ocean drift velocity.
        /// </summary>
        public Vector2 WaterUVScroll { get; set; } = new Vector2(0.015f, -0.045f);

        private readonly Dictionary<string, Dictionary<string, List<EnvironmentKeyframe>>> _subEnvironments =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Ids of the zone's sub-environments (e.g. <c>ev01</c>): indoor areas whose placements link to them through
        /// ZoneDef record +0x4C and are lit by their own keyframes instead of the outdoor weather.
        /// </summary>
        public IEnumerable<string> SubEnvironmentIds => _subEnvironments.Keys;

        public void AddKeyframe(string weather, EnvironmentKeyframe keyframe)
        {
            Add(_weatherKeyframes, weather, keyframe);
            _skyWeathers = null;
        }

        /// <summary>Records that the zone's weather directory <paramref name="weather"/> holds world effects (rain, birds, sea glints).</summary>
        public void AddEffectWeather(string weather)
        {
            if (!string.IsNullOrEmpty(weather)) _effectWeathers.Add(weather);
        }

        /// <summary>
        /// The weather set whose sky and lighting the zone shows for the server's <paramref name="weather"/>: the weather
        /// itself when the zone authors a sky for it (0x2F keyframes or sky layers), otherwise the clear set <c>fine</c>, and
        /// for a zone without one the first of <c>suny</c>, <c>clod</c> and <c>mist</c> it has (#1024). A rain day in West
        /// Ronfaure, which has no <c>rain</c> directory, shows retail's blue sky (local LSB, 2026-12-10: <c>!setweather 6</c>,
        /// 7 and 15 in West Ronfaure and Pashhow Marshlands beside the retail client, 30-90 s after each change).
        /// </summary>
        public string ResolveWeather(string? weather)
        {
            var authored = _skyWeathers ??= CollectSkyWeathers();
            if (!string.IsNullOrEmpty(weather) && authored.Contains(weather)) return weather;
            foreach (var fallback in FairFallback)
            {
                if (authored.Contains(fallback)) return fallback;
            }
            return weather ?? "fine";
        }

        /// <summary>
        /// The weather whose world effects run: the weather itself when the zone has effects for it (Pashhow's wind gusts,
        /// whose directory has no sky), otherwise the sky's set (<see cref="ResolveWeather"/>).
        /// </summary>
        public string ResolveEffectWeather(string? weather) =>
            !string.IsNullOrEmpty(weather) && _effectWeathers.Contains(weather) ? weather : ResolveWeather(weather);

        private HashSet<string> CollectSkyWeathers()
        {
            var authored = new HashSet<string>(_weatherKeyframes.Keys, StringComparer.OrdinalIgnoreCase);
            foreach (var layer in _weatherSkyLayers)
            {
                authored.UnionWith(layer.WeatherIds);
            }
            return authored;
        }

        /// <summary>
        /// Adds a keyframe of sub-environment <paramref name="environmentId"/> (a <c>ev??</c> directory) for a weather.
        /// </summary>
        public void AddSubEnvironmentKeyframe(string environmentId, string weather, EnvironmentKeyframe keyframe)
        {
            if (string.IsNullOrEmpty(environmentId)) return;
            if (!_subEnvironments.TryGetValue(environmentId, out var byWeather))
            {
                byWeather = new Dictionary<string, List<EnvironmentKeyframe>>(StringComparer.OrdinalIgnoreCase);
                _subEnvironments[environmentId] = byWeather;
            }
            Add(byWeather, weather, keyframe);
        }

        /// <summary>
        /// Interpolates sub-environment <paramref name="environmentId"/>'s lighting for the time and weather, or null when
        /// the zone has no such sub-environment.
        /// </summary>
        /// <param name="into">
        /// A keyframe to write a blend between two hours to, reused frame to frame (#724); null makes a new one. The result may
        /// also be one of the stored keyframes (an exact hour), so it is read, never changed.
        /// </param>
        public EnvironmentKeyframe? InterpolateSubEnvironment(string environmentId, float timeOfDayHours, string? weather = null,
            EnvironmentKeyframe? into = null) =>
            _subEnvironments.TryGetValue(environmentId, out var byWeather) ? Interpolate(byWeather, timeOfDayHours, weather, into) : null;

        private static void Add(Dictionary<string, List<EnvironmentKeyframe>> source, string weather, EnvironmentKeyframe keyframe)
        {
            if (!source.TryGetValue(weather, out var list))
            {
                list = new List<EnvironmentKeyframe>();
                source[weather] = list;
            }

            list.Add(keyframe);
            list.Sort((a, b) => a.Hour.CompareTo(b.Hour));
        }

        public void AddKeyFrameCurve(string key, KeyFrameCurve curve)
        {
            if (!string.IsNullOrEmpty(key) && curve != null)
            {
                _keyFrameCurves[key] = curve;
            }
        }

        public void AddParticleGenerator(string key, ParticleGeneratorDefinition generator)
        {
            if (!string.IsNullOrEmpty(key) && generator != null)
            {
                _particleGenerators[key] = generator;
            }
        }

        public void AddWeatherSkyLayer(WeatherSkyLayer layer)
        {
            if (layer != null)
            {
                _weatherSkyLayers.Add(layer);
                _skyWeathers = null;
            }
        }

        /// <summary>
        /// Interpolates lighting, fog, and sky dome slices for the given time of day (in hours, e.g. 14.5 for 2:30 PM), from
        /// the keyframes of <see cref="ResolveWeather"/>'s directory for <paramref name="weather"/>.
        /// An indoor zone (see <see cref="IsIndoorOnly"/>) ignores the weather and keeps its fair-weather keyframes.
        /// </summary>
        public EnvironmentKeyframe? Interpolate(float timeOfDayHours, string? weather = null) =>
            Interpolate(_weatherKeyframes, timeOfDayHours, IsIndoorOnly ? null : ResolveWeather(weather), null);

        /// <summary>
        /// True when every weather keyframe carries the indoor flag (a dungeon, a Mog House room, a stage zone). Such a
        /// zone shows no weather (#612 round 2): Eldieme authors a <c>dust</c> keyframe with a brown 0-39.5 yalm fog that
        /// retail does not show inside, so its own fair-weather lighting and fog stay whatever the server's weather.
        /// </summary>
        public bool IsIndoorOnly
        {
            get
            {
                if (_weatherKeyframes.Count == 0) return false;
                foreach (var frames in _weatherKeyframes.Values)
                {
                    foreach (var frame in frames)
                    {
                        if (!frame.Indoors) return false;
                    }
                }
                return true;
            }
        }

        /// <summary>The sets a weather the zone does not author falls back to, in order (#1024).</summary>
        private static readonly string[] FairFallback = ["fine", "suny", "clod", "mist", "weat", "default"];

        private static EnvironmentKeyframe? Interpolate(Dictionary<string, List<EnvironmentKeyframe>> source, float timeOfDayHours, string? weather,
            EnvironmentKeyframe? into)
        {
            if (source.Count == 0) return null;

            List<EnvironmentKeyframe>? frames = null;
            if (!string.IsNullOrEmpty(weather))
            {
                source.TryGetValue(weather, out frames);
            }

            if (frames == null || frames.Count == 0)
            {
                // A weather with no keyframes of its own takes the clear set's, as retail does (#1024).
                foreach (var pref in FairFallback)
                {
                    if (source.TryGetValue(pref, out frames) && frames.Count > 0)
                    {
                        break;
                    }
                }

                if (frames == null || frames.Count == 0)
                {
                    using var it = source.Values.GetEnumerator();
                    if (it.MoveNext()) frames = it.Current;
                }
            }

            if (frames == null || frames.Count == 0) return null;
            if (frames.Count == 1) return frames[0];

            // Normalize time to [0, 24)
            float tHours = ((timeOfDayHours % 24f) + 24f) % 24f;

            // Find floor and ceil keyframes
            EnvironmentKeyframe floor = frames[^1];
            EnvironmentKeyframe ceil = frames[0];

            for (int i = 0; i < frames.Count; i++)
            {
                if (frames[i].Hour <= tHours)
                {
                    floor = frames[i];
                }
            }

            for (int i = 0; i < frames.Count; i++)
            {
                if (frames[i].Hour > tHours)
                {
                    ceil = frames[i];
                    break;
                }
            }

            if (floor.Hour == ceil.Hour) return floor;

            float t0 = floor.Hour;
            float t1 = ceil.Hour <= floor.Hour ? ceil.Hour + 24f : ceil.Hour;
            float currentT = tHours < floor.Hour ? tHours + 24f : tHours;
            float factor = Math.Clamp((currentT - t0) / (t1 - t0), 0.0f, 1.0f);

            return EnvironmentKeyframe.Lerp(floor, ceil, factor, (int)tHours, into);
        }
    }
}
