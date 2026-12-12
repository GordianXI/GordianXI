// src/Gordian.Core/Animation/ActionRequest.cs
using System;
using System.Collections.Generic;
using System.Threading;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Animation
{
    /// <summary>
    /// How an action picks the motion routine its actor plays.
    /// </summary>
    public enum ActionMotion : byte
    {
        /// <summary>No body motion (the action still delivers its hits).</summary>
        None,

        /// <summary>
        /// A melee swing: one of the actor's standing swing routines <c>ati0</c>-<c>ati9</c> at random, or the moving swing
        /// for the direction it is moving (<c>atf0</c> forward, <c>atb0</c> back, <c>atl0</c> left, <c>atr0</c> right). A
        /// model with the direction swings <c>atnn</c>...<c>atwn</c> plays the one for <see cref="ActionRequest.TargetBearingRadians"/>
        /// instead of a random one (#637).
        /// </summary>
        Swing,

        /// <summary>A counter-attack: the <c>cni0</c> / <c>cnf0</c> / <c>cnb0</c> / <c>cnl0</c> / <c>cnr0</c> family, else a swing.</summary>
        Counter,

        /// <summary>The routine named by <see cref="ActionRequest.Routine"/> (a chant, a release, an item use).</summary>
        Routine,

        /// <summary>The spell release matching the actor's last chant: <c>ca??</c> -> <c>sh??</c>.</summary>
        CastRelease,

        /// <summary>A job ability gesture: the actor's <c>cm0</c> clip (the stand-in when the ability's presentation plays nothing, #132).</summary>
        Ability,

        /// <summary>Stops the actor's sustained action (a chant or item use that was interrupted).</summary>
        Interrupt,

        /// <summary>
        /// An event gesture (opcodes 0x2C / 0x5B / 0x66): the routine named by <see cref="ActionRequest.Routine"/>, from the
        /// actor's event motion banks first, then its model. It replaces whatever action the actor is playing (retail kills
        /// the last action first, XiEvents OpCodes/0x005B).
        /// </summary>
        EventMotion,

        /// <summary>Stops the event gesture named by <see cref="ActionRequest.Routine"/> (an event's 0x50).</summary>
        EventMotionStop
    }

    /// <summary>
    /// One target result an action shows when its motion reaches the hit (S2C 0x028 target + result).
    /// </summary>
    /// <param name="TargetId">Server id of the target.</param>
    /// <param name="Result">The result as decoded: resolution, hit distortion and knockback (<c>Scale</c>), reaction.</param>
    public readonly record struct ActionHit(uint TargetId, CombatActionResult Result);

    /// <summary>
    /// One motion for an actor, built from an S2C 0x028 action by <c>ActionPlaybackQueue</c> on the network thread and
    /// played by the actor's <see cref="EntityAnimationState"/> on the render thread. The hits are delivered to the targets once,
    /// either when the actor's routine reaches its hit tick or, when the actor is not animated (off screen, no model), by the
    /// queue's fallback timer (every target's at once then, as no motion started). Once the actor has started the motion and
    /// the result comes from the presentation's per-target block, the first target's shows at the hit and each further
    /// target's <see cref="HitTargetStepTicks"/> after the one before (#773, <see cref="DeliverHits(long)"/>).
    /// </summary>
    public sealed class ActionRequest
    {
        private readonly object _deliveryLock = new();

        /// <summary>How many of <see cref="Hits"/> have been delivered (under <see cref="_deliveryLock"/>).</summary>
        private int _hitsDelivered;

        /// <summary>When the first hit was delivered, or 0 before (under <see cref="_deliveryLock"/>).</summary>
        private long _firstHitTimestamp;
        private long _acceptedTimestamp;
        private long _startedTimestamp;

        public uint ActorId { get; init; }
        public ActionCategory Category { get; init; }
        public ActionMotion Motion { get; init; }

        /// <summary>The routine to play for <see cref="ActionMotion.Routine"/> (the 0x028 <c>cmd_arg</c> FourCC, e.g. <c>cabk</c>).</summary>
        public string Routine { get; init; } = string.Empty;

        /// <summary>The result's <c>sub_kind</c> (for a basic attack: 0 main hand, 1 off hand, 2/3 kicks, 4 throw).</summary>
        public ushort SubKind { get; init; }

        /// <summary>
        /// Where a basic attack's target stood when the action arrived: radians clockwise from the actor's facing, in
        /// [0, 2π) (0 in front, π/2 on its right, π behind). Null when unknown. A model with the direction swings
        /// <c>atnn</c>...<c>atwn</c> plays the one for this bearing (#637).
        /// </summary>
        public float? TargetBearingRadians { get; init; }

        public IReadOnlyList<ActionHit> Hits { get; init; } = Array.Empty<ActionHit>();

        /// <summary>
        /// The action's presentation DAT (a weapon skill, monster move, job ability or spell, #132), or null: its <c>main</c>
        /// routine replaces the stand-in <see cref="Motion"/> when it plays a clip on the actor, and the renderer plays its
        /// particle effects.
        /// </summary>
        public ActionAsset? Asset { get; init; }

        /// <summary>
        /// The target of a request without hits (an S2C 0x03A magic scheduler, #311): where target-side effects play when
        /// no result names one. 0 for none.
        /// </summary>
        public uint TargetId { get; init; }

        /// <summary>The server id of the first target the action shows a result on (where target-side effects play), or 0.</summary>
        public uint PrimaryTargetId => Hits.Count > 0 ? Hits[0].TargetId : TargetId;

        /// <summary>
        /// Whether the action shows results on more than one target: its presentation then runs on a faster clock, the wait on
        /// the actor's release included (<see cref="TargetPasses.SeveralTargetsTimeScale"/>,
        /// <see cref="EventMotionBank.BuildOnModel"/>'s <c>severalTargets</c>, #773).
        /// </summary>
        public bool HasSeveralTargets => Hits.Count > 1;

        /// <summary>
        /// How many targets the action shows results on, at least 1: the passes its presentation's per-target block plays
        /// (<see cref="TargetPasses"/>, #773). Pass k is <see cref="Hits"/>[k].
        /// </summary>
        public int TargetCount => Math.Max(1, Hits.Count);

        /// <summary>The server id of the target of pass <paramref name="index"/> (<see cref="TargetCount"/>): <see cref="PrimaryTargetId"/> for pass 0.</summary>
        public uint TargetIdOf(int index) => index > 0 && index < Hits.Count ? Hits[index].TargetId : PrimaryTargetId;

        /// <summary><see cref="System.Diagnostics.Stopwatch"/> timestamp the request was built at.</summary>
        public long ReceivedTimestamp { get; init; }

        /// <summary>
        /// A control lock the client holds for this action from its start for this many 60 Hz ticks, on top of any its routine
        /// carries (op 0x2E), or 0. Its source is <see cref="ActionFreezeSource.Held"/>, which no option lifts. The chocobo
        /// dig's <c>chor</c> carries no op 0x2E (<c>ROM/90/14</c>, <c>ROM/169/11</c>), yet retail freezes the rider for the
        /// whole dig, as for a job ability (#540 rounds 3-4).
        /// </summary>
        public int ControlLockTicks { get; init; }

        /// <summary>
        /// Whether the action keeps the body while the actor moves, as an action presentation does, instead of giving way to
        /// the walk or run. The chocobo dig sets it on the rider and on the chocobo: a run in the frame before the freeze
        /// lands would otherwise cut the dig short (#540 rounds 3-4).
        /// </summary>
        public bool KeepsBodyWhileMoving { get; init; }

        /// <summary>
        /// Whether an event script's 0x2C / 0x5B / 0x66 asked for this event gesture (<c>EventDialogController</c>): it shows
        /// its tick 0 on the frame it starts and its routine is traced as ended on the frame after its last clip (#966,
        /// measured on event gestures only). Mount transitions, other characters' emotes and <c>/playroutine</c> also play as
        /// <see cref="ActionMotion.EventMotion"/> and keep their own timing.
        /// </summary>
        public bool IsScriptGesture { get; init; }

        /// <summary>
        /// Whether the action is a KO'd character accepting a Raise (<see cref="CombatActionRecord.IsRaiseAccept"/>, #812). It
        /// plays while its actor lies dead, where every other action waits for it to be alive, and its presentation plays on
        /// the character as on its own target (<see cref="EventMotionBank.BuildOnModel"/>'s <c>onItself</c>), so the
        /// presentation's op 0x09 <c>stnd</c> stands it up before the server's status says it is alive (retail client on
        /// LandSandBoat, 2026-12-05).
        /// </summary>
        public bool IsRaiseAccept { get; init; }

        /// <summary>
        /// Whether the action is the presentation a pet's or Trust's own appearance <c>spop</c> or departure <c>sdep</c> plays
        /// on it with op 0x19 (#889): the body plays its clips (Carbuncle's leap, Garuda's and Shiva's descent and rise). Its
        /// effects and sounds play with the routine that started it (<c>ActionEffectTracker</c>, <c>ActionSoundTracker</c>),
        /// so the trackers take none from the body's routine.
        /// </summary>
        public bool IsPetPresentation { get; init; }

        /// <summary>
        /// Whether the action plays while its actor lies dead: a Raise being accepted (<see cref="IsRaiseAccept"/>), and a
        /// pet's presentation (<see cref="IsPetPresentation"/>), since an avatar's departure arrives with status 3.
        /// </summary>
        public bool PlaysWhileDead => IsRaiseAccept || IsPetPresentation;

        /// <summary>
        /// The presentation's <c>main</c> on <paramref name="model"/> as this action plays it: on one target, on several
        /// (<see cref="HasSeveralTargets"/>) or on itself (<see cref="IsRaiseAccept"/>), from <see cref="EventMotionBank.BuildOnModel"/>.
        /// The body plays it, and the effect and sound trackers match the playing routine against it by reference, so they
        /// all take it from here. Null without a presentation.
        /// </summary>
        public MotionRoutine? PresentationOn(EntityModel model) =>
            Asset?.Motion?.BuildOnModel(model, ActionAsset.MainRoutine, HasSeveralTargets, IsRaiseAccept);

        /// <summary>
        /// The effects <see cref="PresentationOn"/>'s routine starts on <paramref name="model"/> (<see cref="EventMotionBank.GetEffectsOnModel"/>).
        /// An action on itself starts the same ones as on one target: its view changes only the body's links.
        /// </summary>
        public IReadOnlyList<RoutineEffectCue> PresentationEffectsOn(EntityModel model) =>
            Asset?.Motion?.GetEffectsOnModel(model, ActionAsset.MainRoutine, HasSeveralTargets) ?? Array.Empty<RoutineEffectCue>();

        /// <summary>
        /// The sounds <see cref="PresentationOn"/>'s routine plays on <paramref name="model"/>, its audio generators included
        /// (<see cref="ActionAsset.GetSoundsOnModel"/>), those of its per-target block once per target (#773); for an action on
        /// itself the same as on one target.
        /// </summary>
        public IReadOnlyList<RoutineSoundCue> PresentationSoundsOn(EntityModel model) =>
            Asset?.GetSoundsOnModel(model, TargetCount) ?? Array.Empty<RoutineSoundCue>();

        /// <summary>Where the hits go; null for a request that only moves its actor.</summary>
        public IActionHitSink? Sink { get; init; }

        /// <summary>
        /// <see cref="System.Diagnostics.Stopwatch"/> timestamp the actor's animation state took the request into its queue (it is
        /// being animated and will play it), or 0 before.
        /// </summary>
        public long AcceptedTimestamp => Interlocked.Read(ref _acceptedTimestamp);

        /// <summary><see cref="System.Diagnostics.Stopwatch"/> timestamp the actor started the motion, or 0 while it waits.</summary>
        public long StartedTimestamp => Interlocked.Read(ref _startedTimestamp);

        /// <summary>Ticks (60 Hz) from the start of the motion to its hit, set when the actor starts it (-1 while unknown).</summary>
        public int HitTick { get; private set; } = -1;

        /// <summary>
        /// Ticks (60 Hz) between one target's result and the next's, set when the actor starts the motion
        /// (<see cref="Resources.Models.MotionRoutine.HitTargetStepTicks"/>, #773); 0 shows every target's at once.
        /// </summary>
        public int HitTargetStepTicks { get; private set; }

        /// <summary>Whether every target's hit has been delivered.</summary>
        public bool HitsDelivered
        {
            get { lock (_deliveryLock) return _hitsDelivered >= Hits.Count && _firstHitTimestamp != 0; }
        }

        /// <summary>Whether a hit on <paramref name="targetId"/> is still to be delivered.</summary>
        internal bool HasHitPendingOn(uint targetId)
        {
            lock (_deliveryLock)
            {
                for (int i = _hitsDelivered; i < Hits.Count; i++)
                {
                    if (Hits[i].TargetId == targetId) return true;
                }
                return false;
            }
        }

        /// <summary>Whether the first target's hit has been delivered (the rest follow on <see cref="HitTargetStepTicks"/>).</summary>
        public bool HitsStarted
        {
            get { lock (_deliveryLock) return _firstHitTimestamp != 0; }
        }

        /// <summary>
        /// Whether the actor's body motion ended before the routine's hit tick (a presentation whose result shows after its
        /// last clip, e.g. a spell's <c>mdam</c> long after the release): the queue then shows the hits at the hit tick itself.
        /// </summary>
        public bool HitsDetached => Volatile.Read(ref _hitsDetached) != 0;

        private int _hitsDetached;

        /// <summary>Hands the hits to the queue's timer (see <see cref="HitsDetached"/>).</summary>
        public void DetachHits() => Interlocked.Exchange(ref _hitsDetached, 1);

        /// <summary>Records that the actor's animation state took the request into its queue.</summary>
        public void MarkAccepted(long timestamp) => Interlocked.CompareExchange(ref _acceptedTimestamp, timestamp, 0);

        /// <summary>
        /// Records that the actor started playing the request, when its routine lands the hit, and how far apart the targets'
        /// results come (<see cref="HitTargetStepTicks"/>).
        /// </summary>
        public void MarkStarted(long timestamp, int hitTick, int hitTargetStepTicks = 0)
        {
            HitTick = hitTick;
            HitTargetStepTicks = Math.Max(0, hitTargetStepTicks);
            Interlocked.Exchange(ref _startedTimestamp, timestamp);
        }

        /// <summary>Delivers the hits due now (see <see cref="DeliverHits(long)"/>).</summary>
        public void DeliverHits() => DeliverHits(System.Diagnostics.Stopwatch.GetTimestamp());

        /// <summary>
        /// Delivers each target's hit once: the first call delivers the first target's (every target's when
        /// <see cref="HitTargetStepTicks"/> is 0) and starts the clock; target k's is due k steps after it, and this call,
        /// or a later one (<c>ActionPlaybackQueue</c> calls it each frame), delivers those due by <paramref name="now"/>.
        /// In retail each target's result shows with its own pass of the presentation's per-target block (#773).
        /// </summary>
        public void DeliverHits(long now)
        {
            int first, count;
            lock (_deliveryLock)
            {
                if (_firstHitTimestamp == 0) _firstHitTimestamp = now != 0 ? now : 1;
                int due = Hits.Count;
                if (HitTargetStepTicks > 0)
                {
                    double steps = (now - _firstHitTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency * EntityAnimationState.RoutineTicksPerSecond / HitTargetStepTicks;
                    // A sliver of slack, so a frame landing on the due tick counts despite rounding.
                    due = Math.Min(Hits.Count, 1 + (int)Math.Floor(Math.Max(0, steps) + 1e-4));
                }
                first = _hitsDelivered;
                count = due - first;
                if (count <= 0) return;
                _hitsDelivered = due;
            }
            Sink?.DeliverHits(this, first, count);
        }
    }

    /// <summary>Receives an action's hits when its motion lands them.</summary>
    public interface IActionHitSink
    {
        /// <summary>Shows <paramref name="count"/> of the request's hits from <paramref name="first"/> (by target order, #773).</summary>
        void DeliverHits(ActionRequest request, int first, int count);
    }

    /// <summary>
    /// A reaction for a target to play when an action's hit lands on it.
    /// </summary>
    /// <param name="Resolution">Hit, miss, guard, parry, block (or evade).</param>
    /// <param name="Distortion">Hit distortion amount (0, 0.25, 0.5 or 1) from the low two bits of the result's <c>scale</c>.</param>
    /// <param name="KnockbackLevel">Knockback level 0-7 from the upper three bits of <c>scale</c>.</param>
    /// <param name="FromFront">Whether the attacker stands in front of the target (front vs back damage pose).</param>
    /// <param name="ReactKind">The result's reaction (spikes, counter).</param>
    /// <param name="AttackerId">Server id of the actor.</param>
    /// <param name="PushDirectionX">Ground-plane (X, Z) unit vector pushing the target away from the attacker (for knockback).</param>
    /// <param name="PushDirectionZ">See <paramref name="PushDirectionX"/>.</param>
    /// <param name="Timestamp"><see cref="System.Diagnostics.Stopwatch"/> timestamp the hit landed at.</param>
    /// <param name="Result">The whole result (#328: the shared hit routines choose their sounds by its fields).</param>
    /// <param name="Category">The action's category (a melee hit runs the shared <c>dada</c> routines).</param>
    public readonly record struct HitReaction(
        ActionResolution Resolution,
        float Distortion,
        byte KnockbackLevel,
        bool FromFront,
        ActionReactKind ReactKind,
        uint AttackerId,
        float PushDirectionX,
        float PushDirectionZ,
        long Timestamp,
        CombatActionResult Result = default,
        ActionCategory Category = default);
}
