// src/Gordian.Engine/Animation/LevelChangeEffectController.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Events;
using Gordian.Core.World;

namespace Gordian.Engine.Animation
{
    /// <summary>
    /// The level up and level down effects (#581). The server sends no effect packet: LandSandBoat's <c>charutils.cpp</c>
    /// sends S2C 0x02D message 9 ("<c>attains level</c>", commented "Level up animation and message") or 11 ("<c>falls to
    /// level</c>") to the character and everyone in range, and the client plays a fixed effect file on the message's caster
    /// (the character; for 9 the target is the defeated monster). Played on every character it arrives for, as the server
    /// sends it to all in range.
    /// <list type="bullet">
    /// <item>Level up: <see cref="LevelUpFileId"/> (<c>ROM/13/35</c>, xi-tools <c>mv/lists/effects.json</c> "Level Up"). Its
    /// <c>main</c> (170 ticks) plays sound command 0x4A <c>0007</c> (<c>se000007</c>, xi-tools <c>sfx.json</c> "Main Sounds -
    /// Level-Up", <c>StockUiSoundCue.LevelUp</c>) and generator <c>g0s0</c>'s sound 12094 at tick 0, spawns <c>g000</c> and
    /// <c>g001</c> (frame 15, 60 long), and links the actor's <c>mdam</c> at 30 (read 2026-11-15); textures <c>lvup</c>
    /// <c>lvu1</c>-<c>lvu4</c>. Retail (local LSB, <c>581-retail-level-up.mp4</c>, 2026-11-15): an orange "Level Up !!" text
    /// over the character rises in with a streaky reveal and sparkles for about 1 s, holds about 2 s and fades, about 3 s
    /// in all.</item>
    /// <item>Level down: <see cref="LevelDownFileId"/> (<c>ROM/13/34</c>, "Level Down", textures <c>lvdw</c> <c>lvd1</c>):
    /// generator sound 12099, <c>g000</c>, <c>g002</c>, and a 0x29 actor colour fade at 0 and 80. Retail
    /// (<c>581-retail-level-down.mp4</c>): a blue "Level Down..." text while the character darkens to black and back.</item>
    /// <item>Master level up / down (811 / 813): the same files (PROVISIONAL: LandSandBoat never sends either, so neither
    /// could be seen on local LSB). <c>ROM/306/49</c> (file 3704, xi-tools' "Level Up!") is not it: it is the level up file
    /// again with <c>mnp_lvup</c> textures, the Monstrosity (Monipulator) level up.</item>
    /// </list>
    /// </summary>
    public sealed class LevelChangeEffectController
    {
        /// <summary>The basic messages (S2C 0x02D <c>MessageNum</c>, LandSandBoat <c>MsgBasic</c>) that play an effect.</summary>
        public const int LevelUpMessage = 9, LevelDownMessage = 11, MasterLevelUpMessage = 811, MasterLevelDownMessage = 813;

        /// <summary>The level up effect file (<c>ROM/13/35</c>).</summary>
        public const int LevelUpFileId = 3310;

        /// <summary>The level down effect file (<c>ROM/13/34</c>).</summary>
        public const int LevelDownFileId = 3309;

        /// <summary>
        /// The job change effect file (<c>ROM/16/100</c>, xi-tools <c>mv/lists/effects.json</c> "Job Change"): white light and
        /// rings round the character, streaks and bubbles rising, about 4 s (retail on local LSB, 2026-12-15, #1284). No packet
        /// carries it: retail plays it on the character, toward the moogle, after a change at the moogle. Its <c>main</c> fades
        /// the character out over ticks 145-210 and back in over 287-313 (0x29), and spawns the green swirl and the sparkles
        /// (<c>g000</c>-<c>g003</c>) on its target (read 2026-12-24, #1481).
        /// </summary>
        public const int JobChangeFileId = 5038;

        /// <summary>
        /// The moogle model's own Change Jobs routine (model 82, file 1382: <c>job0</c> winds up, then loops the spin
        /// <c>jo1?</c> until another motion replaces it; read 2026-12-24, #1481). The travelling moogles' model has it too.
        /// </summary>
        public const string MoogleRoutine = "job0";

        /// <summary>PROVISIONAL: how far from the character its moogle is looked for, in yalms, wide enough for a Mog House room or a moogle just talked to.</summary>
        public const float MoogleRange = 15f;

        private WorldState? _world;

        /// <summary>
        /// An effect started on an actor: the actor, the effect file and the start (<see cref="ActorColorTrack.Now"/>
        /// seconds). The audio service plays its sounds from it (raised on the network thread).
        /// </summary>
        public event Action<WorldEntity, ActionAsset, double>? EffectStarted;

        /// <summary>The library the effect files come from (the shared one by default; tests set their own).</summary>
        public ActionMotionLibrary Library { get; set; } = ActionMotionLibrary.Shared;

        /// <summary>The effect file a basic message plays on its caster, or 0.</summary>
        public static int EffectFileFor(int messageId) => messageId switch
        {
            LevelUpMessage or MasterLevelUpMessage => LevelUpFileId,
            LevelDownMessage or MasterLevelDownMessage => LevelDownFileId,
            _ => 0,
        };

        /// <summary>Subscribes to a session's battle messages.</summary>
        public void Attach(CombatState combat, WorldState world)
        {
            ArgumentNullException.ThrowIfNull(combat);
            _world = world ?? throw new ArgumentNullException(nameof(world));
            combat.BattleMessageReceived += OnBattleMessage;
        }

        private void OnBattleMessage(CombatMessageRecord record)
        {
            int fileId = EffectFileFor(record.MessageId);
            if (fileId == 0 || _world == null) return;
            WorldEntity? entity = null;
            if (record.CasterId == 0 || !_world.TryGetByServerId(record.CasterId, out entity) || entity == null)
            {
                _world.TryGetByTargetIndex(record.CasterIndex, out entity);
            }
            if (entity == null)
            {
                GordianLog.Debug(LogCategories.Anim, $"Message {record.MessageId}: caster {record.CasterId:X8} not in the world, no effect.");
                return;
            }
            var asset = Library.ResolveEffectFile(fileId);
            if (asset == null)
            {
                GordianLog.Debug(LogCategories.Anim, $"Message {record.MessageId}: effect file {fileId} could not be read.");
                return;
            }
            GordianLog.Debug(LogCategories.Anim, $"Message {record.MessageId} on {entity.ServerId:X8}: {asset}.");
            Play(entity, asset, target: null, ActorColorTrack.Now);
        }

        /// <summary>The moogle the character changes jobs at: the nearest entity whose model has <see cref="MoogleRoutine"/>, or null.</summary>
        public WorldEntity? FindMoogle(WorldEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            WorldEntity? nearest = null;
            float best = float.MaxValue;
            foreach (var other in _world?.GetEntitiesInRadius(entity.Position, MoogleRange) ?? new List<WorldEntity>())
            {
                float distance = Vector3.DistanceSquared(other.Position, entity.Position);
                if (distance >= best || other.Animation.GetRoutineFrames(MoogleRoutine) == 0) continue;
                nearest = other;
                best = distance;
            }
            return nearest;
        }

        /// <summary>
        /// Plays the job change effect (<see cref="JobChangeFileId"/>) on the character whose job changed, toward
        /// <paramref name="moogle"/> (the character itself when there is none, as on the Mog House's second floor;
        /// PROVISIONAL, not compared with retail). The character keeps the look it has now until the effect lets go of it, while it is hidden (<see cref="HoldOf"/>).
        /// LandSandBoat sends the new job (S2C 0x01B) before the new look (0x051) in one datagram (retail packet log on local
        /// LSB, 2026-12-24, #1481), so the look is still the old one here.
        /// </summary>
        public void PlayJobChange(WorldEntity entity, WorldEntity? moogle = null)
        {
            ArgumentNullException.ThrowIfNull(entity);
            if (_world == null) return;
            if (Library.ResolveEffectFile(JobChangeFileId) is not { } asset)
            {
                GordianLog.Debug(LogCategories.Anim, $"Job change effect file {JobChangeFileId} could not be read.");
                return;
            }
            double now = ActorColorTrack.Now;
            if (HoldOf(asset) is { } hold)
            {
                entity.JobChange = new JobChangeFade(entity.DrawnAppearance.Copy(), now + hold.LookTick / ActorColorTrack.FramesPerSecond,
                    now + hold.EndTick / ActorColorTrack.FramesPerSecond);
            }
            GordianLog.Debug(LogCategories.Anim, $"Job change on {entity.ServerId:X8} toward {(moogle == null ? "itself" : $"{moogle.ServerId:X8}")}: {asset}.");
            Play(entity, asset, moogle, now);
        }

        /// <summary>
        /// When the effect lets go of the old look and when its last fade is over, in ticks; null without a hold (0x2E). The look
        /// goes with the hold's end (250), not with the end of the fade out (210): on retail the name plate blinks as the new model loads 4.06-4.24 s after
        /// the 0x01B, and a second change up to then brings the body back in the look from before both (four takes on local LSB,
        /// 2026-12-24, #1481).
        /// </summary>
        private static (int LookTick, int EndTick)? HoldOf(ActionAsset asset)
        {
            if (asset.Effects == null || !asset.Effects.TryGetRoutine(ActionAsset.MainRoutine, out var main)) return null;
            int look = 0, end = 0;
            foreach (var command in main.Commands)
            {
                int commandEnd = command.StartFrame + command.Duration;
                if (command.Kind == SceneCommandKind.ActorHold) look = Math.Max(look, commandEnd);
                if (command.Kind is SceneCommandKind.ActorHold or SceneCommandKind.ActorColor) end = Math.Max(end, commandEnd);
            }
            return look == 0 ? null : (look, end);
        }

        /// <summary>
        /// Plays the effect on <paramref name="entity"/> (toward <paramref name="target"/>, or itself) at once, beside whatever its body is doing: the file's generators
        /// through the viewport (<see cref="WorldState.PostActorEffect"/>, as S2C 0x03A presentations), its 0x29 colour fades
        /// (level down's darkening, the job change's fades) on the actor's colour track, and its sounds through <see cref="EffectStarted"/>. Queued
        /// as a body action (round 1) it waited behind the killing blow's finish (a Stone's finish, retail log 2026-11-15),
        /// went stale after <see cref="EntityAnimationState.StaleActionSeconds"/> and never played.
        /// </summary>
        private void Play(WorldEntity entity, ActionAsset asset, WorldEntity? target, double now)
        {
            if (asset.Effects != null)
            {
                _world!.PostActorEffect(new ActorEffectRequest(entity.ServerId, (target ?? entity).ServerId, string.Empty, asset));
                asset.ScheduleColour(entity.ActorColor, now);
            }
            EffectStarted?.Invoke(entity, asset, now);
        }
    }
}
