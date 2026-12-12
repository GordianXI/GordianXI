// src/Gordian.Core/World/GeomancyModels.cs
namespace Gordian.Core.World
{
    /// <summary>
    /// The models that draw a geomancer's bubbles (#813). Two sets of sixteen monster models carry them, one per Indi
    /// element in <see cref="GeoIndiAura.Element"/>'s order (fire, ice, wind, earth, thunder, water, light, dark for allies,
    /// then the same for enemies): models 1916-1931 (files 52211-52226, effect directories <c>gfar</c>, <c>gice</c> ...
    /// <c>gjda</c>) and 2850-2865 (files 53145-53160, <c>gsfa</c>, <c>gsic</c> ... <c>gsjd</c>). Each has a
    /// <c>geo_</c> motion directory whose <c>init</c> links the effect routine <see cref="BubbleRoutine"/> (op 0x57), which
    /// runs <c>kill</c> and then <c>eff0</c>: a burst of rings, glows and sparkles, played once, and the start of the
    /// model's auto-running generators (light shafts, sparkles, a faint glow, coloured arcs), which keep the bubble up until
    /// the model's <c>stop</c> stops them (op 0x2D; read from the retail DATs, 2026-12-04). LandSandBoat spawns the luopan as models 2850-2856 and 2865 (<c>geomancer.lua</c>
    /// <c>luopanModels</c>), so a luopan draws its bubble from its own model. The Indi aura has no entity: the client draws
    /// it on the player from the model of its element (<see cref="IndiAuraModelId"/>).
    /// Model ids referenced from LandSandBoat (https://github.com/LandSandBoat/server, scripts/globals/job_utils/geomancer.lua).
    /// **Beyond XiPackets / LandSandBoat:** neither says which model draws the Indi aura.
    /// </summary>
    public static class GeomancyModels
    {
        /// <summary>The first model of the older set (fire, for allies).</summary>
        public const uint FirstSetStart = 1916;

        /// <summary>The first model of the newer set (fire, for allies), the luopans LandSandBoat spawns.</summary>
        public const uint SecondSetStart = 2850;

        /// <summary>Models (and Indi elements) per set.</summary>
        public const uint SetSize = 16;

        /// <summary>The effect routine a geomancy model's <c>init</c> links (op 0x57): its bubble.</summary>
        public const string BubbleRoutine = "star";

        /// <summary>
        /// How long after another player's Indi- aura appears (S2C 0x00D) retail starts its bubble
        /// (<see cref="BubbleRoutine"/>), in 60 Hz effect frames: 20 (0.33 s), the mean of three takes. Two retail cameras
        /// watching a Tarutaru geomancer on local LSB (West Sarutabaruta, 2026-12-10, <c>ffxi rig</c>) got the aura flag with
        /// the 0x028 finish and played <c>star</c>'s sound 7195 (its frame 70) and 7198 / 7204 (frame 120) at times that put
        /// <c>star</c>'s start 0.45 s (Indi-Regen), 0.46 s (Indi-Fury) and 0.09 s (Indi-Regen) after the flag, both cameras
        /// within 0.01 s of each other each time; a fourth take at night, timed by the flare alone, put it near 0.75 s.
        /// GordianXI started <c>star</c> on the flag, so its flare came 0.2 to 0.45 s before retail's (#939).
        /// PROVISIONAL: why retail waits, and why the wait varies, is not known (nothing in the
        /// model's routines or the server explains it).
        /// </summary>
        public const int IndiAuraStartDelayFrames = 20;

        /// <summary>
        /// The same wait for the local player's own aura (S2C 0x037), longer than a watcher's: 48 frames (0.80 s). The
        /// caster's own retail client, Indi-Regen and Indi-Fury in turn four times (Bibiki Bay, 2026-12-10), got the flag
        /// with the 0x028 finish and played 7195 +1.97 s and 7198 / 7204 +2.79 s after it every time, a model already loaded
        /// included (#939). PROVISIONAL, as <see cref="IndiAuraStartDelayFrames"/>.
        /// </summary>
        public const int OwnIndiAuraStartDelayFrames = 48;

        /// <summary>Whether <paramref name="modelId"/> is one of the geomancy models, of either set.</summary>
        public static bool IsBubbleModel(uint modelId) =>
            modelId - FirstSetStart < SetSize || modelId - SecondSetStart < SetSize;

        /// <summary>
        /// Whether <paramref name="modelId"/> is one of the newer set, 2850-2865, the set the luopan entity wears (LandSandBoat
        /// spawns 2850-2856 and 2865); the older set, 1916-1931, is not: GordianXI draws only the Indi- aura from it
        /// (<see cref="IndiAuraModelId"/>). Retail draws no name plate over an entity wearing a newer-set model, and keeps the
        /// target window's name and HP gauge (<c>NamePlateStyle</c>, #825). Retail check on local LandSandBoat, West
        /// Sarutabaruta, 2026-12-07: no plate over a geomancer's own Geo-Regen luopan (model 2856), nor over a monster dummy
        /// spawned wearing model 2856 with plain monster flags (0x00E flags1 0x01, flags3 0), while a dummy wearing model 1916
        /// of the older set, and the goblin dummy carrying the luopan's flags1 byte 0x8B, kept theirs. Neither the packet nor
        /// the models' <c>info</c> section (the same 16 bytes in both sets) marks the luopans apart, so the model id is what
        /// the rule keys on (*inference*).
        /// **Beyond XiPackets / LandSandBoat.**
        /// </summary>
        public static bool IsLuopanModel(uint modelId) => modelId - SecondSetStart < SetSize;

        /// <summary>
        /// The model whose bubble draws the Indi aura of <paramref name="element"/> (0-15): the older set's model of that
        /// element (1916 + element), not the luopan LandSandBoat spawns. Its effects match retail's Indi- aura (the arcs, the
        /// flash, the sparkle ring); the newer set's luopan-only <c>mh00</c> adds an orb and rings retail does not draw on the
        /// caster (<c>ffxi rig</c> on local LandSandBoat, West Sarutabaruta, 2026-12-04, #813).
        /// </summary>
        public static uint IndiAuraModelId(byte element) => FirstSetStart + (uint)(element & 0x0F);
    }
}
