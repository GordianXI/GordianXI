// src/Gordian.Engine/Animation/ActionPlaybackQueue.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;

namespace Gordian.Engine.Animation
{
    /// <summary>
    /// Bridges S2C 0x028 combat actions (<see cref="CombatState.ActionExecuted"/>) into entity animation: each action becomes
    /// one or more <see cref="ActionRequest"/>s on its actor's <see cref="EntityAnimationState"/> (a basic attack round plays
    /// one swing per result), and each request's results become <see cref="HitReaction"/>s on the targets when the actor's
    /// routine reaches its hit. When the actor is not being animated (off screen, no model) the queue shows the hits itself,
    /// shortly after they would have landed, so targets never miss their reactions. A presentation whose result comes from
    /// its per-target block shows the targets' results one after another (#773, <see cref="ActionRequest.DeliverHits(long)"/>):
    /// the queue delivers the later ones as they fall due.
    /// <para>
    /// What the action plays follows the packet's <c>cmd_no</c> / <c>cmd_arg</c> (XiPackets 0x0028): a basic attack's
    /// <c>cmd_arg</c> is the routine <c>atk0</c>, which dispatches to the weapon's swings; the start packets of casts, item
    /// uses, ranged attacks and readied skills carry the actor's routine FourCC (<c>cabk</c>, <c>cait</c>, <c>calg</c>,
    /// <c>cate</c>), or an <c>sp??</c> one when interrupted; a finished spell plays the release of the chant (<c>ca??</c> to
    /// <c>sh??</c>). Finished weapon skills, monster moves, pet skills, job abilities and spells also carry their presentation
    /// DAT (<see cref="ActionRequest.Asset"/>, from the result's <c>sub_kind</c> through <see cref="ActionMotionLibrary"/>, #132),
    /// whose <c>main</c> the actor plays instead of the stand-in.
    /// </para>
    /// Packet semantics referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x0028) and
    /// LandSandBoat (https://github.com/LandSandBoat/server, src/map/attack.h AttackAnimation, enums/action/knockback.h,
    /// enums/action/hit_distortion.h).
    /// </summary>
    public sealed class ActionPlaybackQueue : IActionHitSink, IDisposable
    {
        /// <summary>Hits of a request no animation state took up (actor off screen or without a model) show after this long.</summary>
        public const float UnacceptedHitSeconds = 0.7f;

        /// <summary>Hits of a request waiting in an animated actor's queue show after this long if it never starts.</summary>
        public const float QueuedHitSeconds = 3.0f;

        /// <summary>Hits of a started request show this long after its hit tick if the actor stopped being animated.</summary>
        public const float StartedHitSlackSeconds = 0.5f;

        private readonly CombatState _combat;
        private readonly WorldState _world;
        private readonly List<ActionRequest> _outstanding = new();

        /// <summary>The requests <see cref="Update(long)"/> shows hits of this frame, kept to spare a list a frame (under <see cref="_updateLock"/>).</summary>
        private readonly List<ActionRequest> _due = new();

        /// <summary>Serializes <see cref="Update(long)"/>, whose <see cref="_due"/> list is shared.</summary>
        private readonly object _updateLock = new();
        private readonly object _lock = new();

        /// <summary>Raised on the delivering thread when a hit lands on a target (after its reaction is queued).</summary>
        public event Action<WorldEntity, HitReaction>? HitLanded;

        /// <param name="combat">The combat state whose actions are played.</param>
        /// <param name="world">The entities.</param>
        /// <param name="library">
        /// Where weapon skill, monster move, job ability and spell presentations are read from (#132); null plays the
        /// stand-ins (a swing, the <c>cm0</c> clip, the chant's release).
        /// </param>
        public ActionPlaybackQueue(CombatState combat, WorldState world, ActionMotionLibrary? library = null)
        {
            _combat = combat ?? throw new ArgumentNullException(nameof(combat));
            _world = world ?? throw new ArgumentNullException(nameof(world));
            Library = library;
            _combat.ActionExecuted += Dispatch;
            _world.EntityUpdated += FadeOutInvisibleBodyWithNoHitComing;
        }

        /// <summary>Where action presentations are read from, or null for the stand-ins.</summary>
        public ActionMotionLibrary? Library { get; }

        /// <summary>The requests whose hits have not all been shown yet, oldest first (a copy).</summary>
        internal ActionRequest[] Outstanding()
        {
            lock (_lock) return _outstanding.ToArray();
        }

        /// <summary>Requests whose hits have not been shown yet.</summary>
        public int OutstandingCount
        {
            get { lock (_lock) return _outstanding.Count; }
        }

        /// <summary>Hit distortion (0, 0.25, 0.5, 1) from the low two bits of a result's <c>scale</c> (XiPackets 0x0028).</summary>
        public static float DistortionOf(byte scale) => (scale & 3) switch
        {
            1 => 0.25f,
            2 => 0.5f,
            3 => 1.0f,
            _ => 0f
        };

        /// <summary>Knockback level 0-7 from the upper three bits of a result's <c>scale</c> (LandSandBoat <c>Knockback</c>).</summary>
        public static byte KnockbackLevelOf(byte scale) => (byte)((scale >> 2) & 7);

        /// <summary>
        /// The routine a KO'd character's body plays when it accepts a Raise (#812) and its presentation cannot be read: its
        /// get-up (a race's <c>std?</c> clip, 200 ticks), not the release a finished spell plays. The raise presentations run
        /// it on the character with op 0x09, at tick 29 (Raise III at 64; <see cref="EventMotionBank.BuildOnModel"/>'s
        /// <c>onItself</c>).
        /// </summary>
        public const string RaiseStandRoutine = "stnd";

        /// <summary>
        /// Reads a 0x028 <c>cmd_arg</c> as the routine FourCC it carries (little-endian ASCII, e.g. 812348513 = <c>atk0</c>),
        /// or an empty string when it is an id instead.
        /// </summary>
        public static string FourCcOf(uint value)
        {
            Span<char> chars = stackalloc char[4];
            for (int i = 0; i < 4; i++)
            {
                byte b = (byte)(value >> (8 * i));
                if (b < 0x20 || b > 0x7E) return string.Empty;
                chars[i] = (char)b;
            }
            return new string(chars);
        }

        /// <summary>Turns one action into requests on its actor (network thread).</summary>
        public void Dispatch(CombatActionRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            long now = Stopwatch.GetTimestamp();
            _world.TryGetByServerId(record.ActorId, out var actor);

            if (record.Category == ActionCategory.BasicAttack)
            {
                // One swing per result: a double attack or dual wield round swings each hit in turn.
                foreach (var target in record.Targets)
                {
                    _world.TryGetByServerId(target.TargetId, out var targetEntity);
                    float? bearing = BearingOf(actor, targetEntity);
                    foreach (var result in target.Results)
                    {
                        Post(actor, new ActionRequest
                        {
                            ActorId = record.ActorId,
                            Category = record.Category,
                            Motion = ActionMotion.Swing,
                            SubKind = result.Animation,
                            TargetBearingRadians = bearing,
                            Hits = [new ActionHit(target.TargetId, result)],
                            ReceivedTimestamp = now,
                            Sink = this
                        });
                    }
                }
                return;
            }

            var (motion, routine) = MotionFor(record);
            ushort subKind = record.Targets.Count > 0 && record.Targets[0].Results.Count > 0 ? record.Targets[0].Results[0].Animation : (ushort)0;
            var asset = ResolveAsset(record.Category, subKind, actor);
            var hits = new List<ActionHit>(record.Targets.Count);
            foreach (var target in record.Targets)
            {
                if (target.Results.Count > 0) hits.Add(new ActionHit(target.TargetId, target.Results[0]));
            }

            // Start packets name the actor as their only target; they show nothing on it.
            if (IsStart(record.Category)) hits.Clear();
            if (record.IsRaiseAccept)
            {
                GordianLog.Debug(LogCategories.Anim, $"Action MagicFinish on {record.ActorId:X8}: raise accept, plays on the dead body ({(asset != null ? "presentation" : routine)}).");
            }

            Post(actor, new ActionRequest
            {
                ActorId = record.ActorId,
                Category = record.Category,
                Motion = motion,
                Routine = routine,
                SubKind = subKind,
                Hits = hits,
                Asset = asset,
                IsRaiseAccept = record.IsRaiseAccept,
                ReceivedTimestamp = now,
                Sink = this
            });
        }

        /// <summary>
        /// The presentation DAT of a finish packet (#132): a weapon skill by the actor's race (a fixed-model actor has no
        /// weapon skill bank and keeps the stand-in), the others by the animation number alone.
        /// </summary>
        private ActionAsset? ResolveAsset(ActionCategory category, ushort animation, WorldEntity? actor)
        {
            var library = Library;
            if (library == null || ActionMotionLibrary.KindOf(category) is not { } kind) return null;
            var race = CharacterRace.Unknown;
            if (kind == ActionAssetKind.WeaponSkill)
            {
                var appearance = actor?.DrawnAppearance;
                if (appearance == null || appearance.ModelId > 0) return null;
                race = (CharacterRace)((appearance.FaceModel >> 8) & 0xFF);
            }
            try
            {
                long started = Stopwatch.GetTimestamp();
                var asset = library.Resolve(category, animation, race);
                GordianLog.Debug(LogCategories.Anim, $"Action {category} animation {animation} on {actor?.ServerId ?? 0:X8}: " +
                    (asset != null ? $"{asset} ({Seconds(started, Stopwatch.GetTimestamp()) * 1000f:F1} ms)" : "no presentation (stand-in)"));
                return asset;
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Anim, $"Action {category} animation {animation}: presentation not read ({ex.Message}).");
                return null;
            }
        }

        private static bool IsStart(ActionCategory category) => category is ActionCategory.SkillStart or ActionCategory.MagicStart
            or ActionCategory.ItemStart or ActionCategory.AbilityStart or ActionCategory.RangedStart;

        /// <summary>The motion an action's actor plays, by <c>cmd_no</c> and <c>cmd_arg</c>.</summary>
        internal static (ActionMotion Motion, string Routine) MotionFor(CombatActionRecord record)
        {
            string fourCc = FourCcOf(record.ActionId);
            switch (record.Category)
            {
                case ActionCategory.MagicStart:
                case ActionCategory.ItemStart:
                case ActionCategory.SkillStart:
                case ActionCategory.RangedStart:
                    if (fourCc.Length == 0) return (ActionMotion.None, string.Empty);
                    return fourCc.StartsWith("sp", StringComparison.Ordinal) ? (ActionMotion.Interrupt, fourCc) : (ActionMotion.Routine, fourCc);

                case ActionCategory.MagicFinish:
                    return record.IsRaiseAccept ? (ActionMotion.Routine, RaiseStandRoutine) : (ActionMotion.CastRelease, string.Empty);

                case ActionCategory.ItemFinish:
                    return (ActionMotion.Routine, "shit");

                case ActionCategory.RangedFinish:
                    return fourCc.Length > 0 ? (ActionMotion.Routine, fourCc) : (ActionMotion.None, string.Empty);

                // Weapon skills and monster / pet skills play their presentation DAT (ActionRequest.Asset, #132); a swing stands in
                // where it plays nothing on the actor.
                case ActionCategory.SkillFinish:
                case ActionCategory.MobSkillFinish:
                case ActionCategory.PetSkillFinish:
                    return (ActionMotion.Swing, string.Empty);

                case ActionCategory.AbilityFinish:
                case ActionCategory.Dancer:
                case ActionCategory.RuneFencer:
                    return (ActionMotion.Ability, string.Empty);

                default:
                    return (ActionMotion.None, string.Empty);
            }
        }

        private void Post(WorldEntity? actor, ActionRequest request)
        {
            if (request.Hits.Count > 0)
            {
                lock (_lock) _outstanding.Add(request);
            }
            if (actor != null && request.Motion != ActionMotion.None)
            {
                actor.Animation.EnqueueAction(request);
            }
        }

        /// <summary>
        /// Shows the hits of requests whose actor is not animating them in time, and the later targets' hits of requests
        /// whose first hit has shown (render thread, once per frame).
        /// </summary>
        public void Update() => Update(Stopwatch.GetTimestamp());

        /// <summary><see cref="Update()"/> at a given <see cref="Stopwatch"/> timestamp.</summary>
        public void Update(long now)
        {
            // Two viewports may tick one session (a pop-out showing the same character); _due is theirs one at a time.
            lock (_updateLock)
            {
                var due = _due;
                due.Clear();
                lock (_lock)
                {
                    for (int i = _outstanding.Count - 1; i >= 0; i--)
                    {
                        var request = _outstanding[i];
                        if (request.HitsDelivered)
                        {
                            _outstanding.RemoveAt(i);
                        }
                        else if (request.HitsStarted || IsOverdue(request, now))
                        {
                            due.Add(request);
                        }
                    }
                }

                if (due.Count == 0) return;
                for (int i = due.Count - 1; i >= 0; i--) due[i].DeliverHits(now);
                due.Clear();
                // A request stays until every target's hit has shown (#773).
                lock (_lock) _outstanding.RemoveAll(r => r.HitsDelivered);
            }
        }

        private static bool IsOverdue(ActionRequest request, long now)
        {
            long started = request.StartedTimestamp;
            if (started != 0 && request.HitsDetached)
            {
                // The body motion ended before its hit: the result shows at the hit tick itself.
                return Seconds(started, now) >= Math.Max(0, request.HitTick) / EntityAnimationState.RoutineTicksPerSecond;
            }
            if (started != 0)
            {
                float hitSeconds = Math.Max(0, request.HitTick) / EntityAnimationState.RoutineTicksPerSecond;
                return Seconds(started, now) > hitSeconds + StartedHitSlackSeconds;
            }

            long accepted = request.AcceptedTimestamp;
            if (accepted != 0) return Seconds(accepted, now) > QueuedHitSeconds;
            return Seconds(request.ReceivedTimestamp, now) > UnacceptedHitSeconds;
        }

        private static float Seconds(long from, long to) => (float)(to - from) / Stopwatch.Frequency;

        /// <summary>
        /// Queues the reactions of <paramref name="count"/> of the request's hits from <paramref name="first"/> on their targets
        /// (each hit once, on whichever thread shows it).
        /// </summary>
        public void DeliverHits(ActionRequest request, int first, int count)
        {
            ArgumentNullException.ThrowIfNull(request);
            long now = Stopwatch.GetTimestamp();
            _world.TryGetByServerId(request.ActorId, out var actor);
            if (request.HitTargetStepTicks > 0 && request.HasSeveralTargets)
            {
                GordianLog.Debug(LogCategories.Anim, $"Results {first + 1}-{first + count} of {request.Hits.Count} from {request.ActorId:X8} " +
                    $"({request.Category}, one target every {request.HitTargetStepTicks} ticks).");
            }

            for (int i = Math.Max(0, first); i < Math.Min(request.Hits.Count, first + count); i++)
            {
                var hit = request.Hits[i];
                if (!_world.TryGetByServerId(hit.TargetId, out var target) || target == null) continue;

                var reaction = BuildReaction(actor, target, hit, now, request.Category);
                target.Animation.EnqueueReaction(reaction);
                GordianLog.Debug(LogCategories.Anim, $"Hit of {request.Category} from {request.ActorId:X8} lands on {hit.TargetId:X8} " +
                    $"{Seconds(request.ReceivedTimestamp, now) * 1000f:F0} ms after its packet.");
                // The action that turned the target invisible has landed: its body fades out now (#777).
                if (target.FadeOutInvisibleBody(WorldEntity.ClockSeconds))
                {
                    GordianLog.Debug(LogCategories.Anim, $"0x{target.ServerId:X8} is invisible and the hit landed: body fades out now (#777).");
                }
                HitLanded?.Invoke(target, reaction);
            }
        }

        /// <summary>Whether an action still to land has a hit on <paramref name="targetId"/>.</summary>
        internal bool HasHitPendingOn(uint targetId)
        {
            lock (_lock)
            {
                foreach (var request in _outstanding)
                {
                    if (request.HasHitPendingOn(targetId)) return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Starts the fade of a body kept under InvisFlag at once when no action still to land is aimed at the entity (#777):
        /// the flag came after the hit, or from something other than an action (a GM hiding). Retail keeps the body of a
        /// character turning invisible until the spell or item that made it so lands on it (the maintainer's check,
        /// 2026-12-06, West Ronfaure: the body stays through Invisible's effect and is gone about 3.8 s after the finish
        /// packet); <see cref="DeliverHits"/> starts the fade then.
        /// </summary>
        private void FadeOutInvisibleBodyWithNoHitComing(WorldEntity entity)
        {
            if (!entity.KeepsInvisibleBody || HasHitPendingOn(entity.ServerId)) return;
            if (entity.FadeOutInvisibleBody(WorldEntity.ClockSeconds))
            {
                GordianLog.Debug(LogCategories.Anim, $"0x{entity.ServerId:X8} turned invisible with no hit coming: body fades out now (#777).");
            }
        }

        /// <summary>
        /// Where <paramref name="target"/> stands as seen from <paramref name="actor"/>: radians clockwise from the actor's
        /// server heading, in [0, 2π). Null when either is unknown or they stand on the same spot (#637).
        /// </summary>
        internal static float? BearingOf(WorldEntity? actor, WorldEntity? target)
        {
            if (actor == null || target == null || ReferenceEquals(actor, target)) return null;
            float dx = target.Position.X - actor.Position.X;
            float dz = target.Position.Z - actor.Position.Z;
            if ((dx * dx) + (dz * dz) < 1e-6f) return null;
            float bearing = WorldEntity.HeadingOf(dx, dz) - actor.HeadingRadians;
            return bearing < 0f ? bearing + MathF.Tau : bearing;
        }

        /// <summary>
        /// Builds a target's reaction: which damage pose (the attacker in front of the target or behind), how hard, and the
        /// direction a knockback pushes (away from the attacker).
        /// </summary>
        internal static HitReaction BuildReaction(WorldEntity? actor, WorldEntity target, ActionHit hit, long timestamp,
            ActionCategory category = default)
        {
            bool fromFront = true;
            Vector2 push = WorldEntity.ForwardOf(target.HeadingRadians) * -1f;
            if (actor != null && !ReferenceEquals(actor, target))
            {
                var toActor = new Vector2(actor.Position.X - target.Position.X, actor.Position.Z - target.Position.Z);
                if (toActor.LengthSquared() > 1e-6f)
                {
                    toActor = Vector2.Normalize(toActor);
                    fromFront = Vector2.Dot(toActor, WorldEntity.ForwardOf(target.HeadingRadians)) >= 0f;
                    push = -toActor;
                }
            }

            var result = hit.Result;
            return new HitReaction(
                result.Resolution,
                DistortionOf(result.Scale),
                KnockbackLevelOf(result.Scale),
                fromFront,
                result.HasReaction ? result.ReactionKind : ActionReactKind.None,
                actor?.ServerId ?? 0,
                push.X,
                push.Y,
                timestamp,
                result,
                category);
        }

        public void Dispose()
        {
            _combat.ActionExecuted -= Dispatch;
            _world.EntityUpdated -= FadeOutInvisibleBodyWithNoHitComing;
        }
    }
}
