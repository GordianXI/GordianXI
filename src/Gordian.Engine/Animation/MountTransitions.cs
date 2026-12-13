// src/Gordian.Engine/Animation/MountTransitions.cs
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Gordian.Core.Animation;
using Gordian.Core.World;

namespace Gordian.Engine.Animation
{
    /// <summary>
    /// What a player's mount looks like this frame (#437): the mount to draw (the one ridden, or the one leaving after a
    /// dismount), whether the rider is still drawn from its riding pack, and how far the leaving mount has run off and how
    /// opaque it still is.
    /// </summary>
    /// <param name="Mount">The mount to draw; <see cref="MountAppearance.None"/> for nothing.</param>
    /// <param name="RiderSeated">The rider plays its riding pack (mounted, or a chocobo dismount's <c>coff</c>).</param>
    /// <param name="Departing">The mount is leaving: drawn on its own, running off.</param>
    /// <param name="ForwardYalms">How far ahead of the rider a leaving mount is.</param>
    /// <param name="Alpha">The leaving mount's opacity (1 opaque, 0 gone).</param>
    public readonly record struct MountFrame(MountAppearance Mount, bool RiderSeated, bool Departing = false, float ForwardYalms = 0f, float Alpha = 1f)
    {
        public static readonly MountFrame None = new(MountAppearance.None, false);
    }

    /// <summary>
    /// Plays a player's dismount and chocobo dig (#437) from the riding routines in the retail data, and keeps a dismounted
    /// player's mount drawn while it leaves.
    /// <list type="bullet">
    /// <item><b>Mount-up</b> plays nothing: the rider appears seated on the mount at once.</item>
    /// <item><b>An event's mount</b> (<see cref="WorldEntity.EventMount"/>, #1034) comes and goes at once both ways: an
    /// event that ends with the actor seated plays no dismount, as the server's own mount may follow it a round trip later.</item>
    /// <item><b>Dig</b> (S2C 0x02F, <see cref="PlayDig"/>): the rider plays its pack's <c>chor</c> and the chocobo its own
    /// <c>chor</c>, both <c>chh</c> for 168 ticks (<c>ROM/90/14</c> <c>hm_c/chor</c>, <c>ROM/169/11</c> <c>cyl_/chor</c>); the
    /// chocobo's starts the generators <c>chov</c> / <c>cho0</c> / <c>cho1</c> and sound 8077 at ticks 64, 78, 102 and 110.
    /// <c>chh</c> starts and ends seated (Hume male hips 1.78 yalms at both ends, 1.40 in the middle), so nothing pops. Round 1
    /// (2026-10-24) played it on mounting and the maintainer saw the chocobo dig. Other mounts carry no <c>chor</c> (the raptor,
    /// file 102706, and the mount rider pack <c>ROM/351/61</c> have only <c>coff</c> / <c>cdam</c>), and only a chocobo digs.</item>
    /// <item><b>Dismount, chocobo</b>: the rider plays <c>coff</c> (<c>ch1</c> 104 ticks, then <c>ch2</c> 72, 180 in all), which
    /// ends standing at the rider's origin (Hume male hips 1.04, 0.06 behind). The chocobo's <c>coff</c> plays <c>ch1</c> 0-104,
    /// <c>run</c> from 100, op 0x6E from tick 102 for 72 ticks with 3.0, and op 0x29 to alpha 0 from tick 150 over 12.</item>
    /// <item><b>Dismount, other mounts</b>: the rider's <c>coff</c> only stands idle (<c>idl</c>, 80 ticks), so it is on foot at
    /// once; the mount's <c>moun/coff</c> plays <c>run</c>, op 0x6E from tick 2 for 72 ticks with 10.0, and fades over 50-74.</item>
    /// <item><b>Knocked off</b> (<c>cdam</c>, <see cref="KnockedOff"/>): the same on every mount checked (the chocobo
    /// <c>ROM/169/11</c>, the raptor 102706, Fenrir 102714): clip <c>dam</c> for 4 ticks, op 0x6E from tick 4 for 120 ticks
    /// with 8.0, op 0x29 to alpha 0 from tick 94 over 30 (124 in all; the raptor's and Fenrir's also link <c>vdam</c>). A
    /// chocobo's rider plays its pack's <c>cdam</c> (45 ticks, clips for 6 then 36) seated, then stands; any other rider is on
    /// foot at once, as for <c>coff</c>. *Inference*: no reference says what plays <c>cdam</c>. GordianXI plays it when the
    /// local player loses its mount without having asked (<see cref="NoteDismountRequest"/>): LandSandBoat removes the
    /// mount itself when its time runs out or the player attacks (C2S 0x01A Attack). Another player's dismount always
    /// plays <c>coff</c>, as nothing on the wire tells the two apart.</item>
    /// </list>
    /// *Inference*: op 0x6E is read as moving the actor forward by its float in yalms over its duration; 10 yalms in 72 ticks
    /// is 8.3 yalms/s, the mounted speed the retail capture measures (Mounts.mp4: 7.8-8.2). No reference names the op.
    /// <para>
    /// A player first seen already mounted (zone-in, coming into range) plays nothing either. Shared by every viewport and timed in
    /// wall time, so two windows drawing one world play each transition once.
    /// </para>
    /// </summary>
    public static class MountTransitions
    {
        /// <summary>The chocobo dig routine (the chocobo and its rider).</summary>
        public const string DigRoutine = "chor";

        /// <summary>
        /// The length of <see cref="DigRoutine"/> in 60 Hz ticks (rider and chocobo both play <c>chh</c> for 168 ticks), and
        /// how long the dig freezes its rider. <c>chor</c> carries no control lock (op 0x2E) in either DAT, where the rider's
        /// <c>coff</c> does (0-180), but retail freezes the rider for the whole dig, moving and turning, as for a job ability
        /// (the maintainer, #540 round 3): <see cref="PlayDig"/> holds the lock itself on the same action-freeze path
        /// (<see cref="ActionRequest.ControlLockTicks"/>), under <see cref="ActionFreezeSource.Held"/>, which no option lifts
        /// (round 4: JaZero never lifted the dig freeze in retail).
        /// </summary>
        public const int DigTicks = 168;

        /// <summary>The dismount routine (every mount and rider pack).</summary>
        public const string DismountRoutine = "coff";

        /// <summary>The knocked-off dismount routine (every mount and rider pack, #437).</summary>
        public const string KnockedOffRoutine = "cdam";

        /// <summary>The chocobo rider's <c>cdam</c>: 45 ticks (clips for 6 then 36).</summary>
        public const int ChocoboRiderKnockedOffTicks = 45;

        /// <summary>
        /// How long after the local player asks to dismount (C2S 0x01A Dismount) losing its mount counts as asked, in
        /// seconds; past it the mount knocks it off (<c>cdam</c>). The server answers within a round trip.
        /// </summary>
        public const double DismountRequestSeconds = 5.0;

        /// <summary>The chocobo rider's <c>coff</c>: <c>ch1</c> 104 ticks then <c>ch2</c> 72.</summary>
        public const int ChocoboRiderDismountTicks = 180;

        /// <summary>How a leaving mount moves and fades (60 Hz ticks, yalms), read from its <c>coff</c>.</summary>
        public readonly record struct DepartProfile(int TotalTicks, int MoveStart, int MoveTicks, float MoveYalms, int FadeStart, int FadeTicks);

        /// <summary>The chocobo's <c>cyl_/coff</c> (<c>ROM/169/11</c>).</summary>
        public static readonly DepartProfile Chocobo = new(174, 102, 72, 3.0f, 150, 12);

        /// <summary>Every other mount's <c>moun/coff</c> (checked on the raptor, file 102706).</summary>
        public static readonly DepartProfile OtherMount = new(74, 2, 72, 10.0f, 50, 24);

        /// <summary>Every mount's <c>cdam</c> (the chocobo <c>ROM/169/11</c>, the raptor 102706 and Fenrir 102714 agree).</summary>
        public static readonly DepartProfile KnockedOff = new(124, 4, 120, 8.0f, 94, 30);

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, long> DismountRequests = new();

        /// <summary>
        /// Notes that the local player <paramref name="serverId"/> asked to dismount (the command menu's Dismount,
        /// <c>/dismount</c>): losing its mount in the next <see cref="DismountRequestSeconds"/> plays <c>coff</c>.
        /// </summary>
        public static void NoteDismountRequest(uint serverId) => DismountRequests[serverId] = Stopwatch.GetTimestamp();

        private sealed class State
        {
            public MountAppearance Last;
            /// <summary>Whether <see cref="Last"/> was an event's mount (<see cref="WorldEntity.EventMount"/>).</summary>
            public bool LastFromEvent;
            public MountAppearance Departing;
            public long DepartStart;
            public bool RiderLeft;
            public DepartProfile Profile;
            public int RiderTicks;
        }

        private static readonly ConditionalWeakTable<WorldEntity, State> States = new();

        /// <summary>
        /// The mount to draw for <paramref name="entity"/> this frame, starting a mount-up or dismount when its mount changed
        /// since the last call. <paramref name="moving"/> ends a chocobo rider's dismount pose early (it walks off on foot).
        /// </summary>
        /// With <paramref name="isLocalPlayer"/>, a dismount it did not ask for (<see cref="NoteDismountRequest"/>) knocks it off.
        public static MountFrame Observe(WorldEntity entity, bool moving, bool isLocalPlayer = false) =>
            Observe(entity, moving, Stopwatch.GetTimestamp(), isLocalPlayer);

        internal static MountFrame Observe(WorldEntity entity, bool moving, long now, bool isLocalPlayer = false)
        {
            ArgumentNullException.ThrowIfNull(entity);
            var eventMount = entity.EventMount;
            var current = eventMount ?? entity.Mount;
            if (!States.TryGetValue(entity, out var state))
            {
                States.AddOrUpdate(entity, new State { Last = current, LastFromEvent = eventMount.HasValue });
                return current.IsMounted ? new MountFrame(current, true) : MountFrame.None;
            }

            lock (state)
            {
                if (current.IsMounted != state.Last.IsMounted)
                {
                    // An event's mount comes and goes at once (#1034): its end is no dismount, and the server's own mount
                    // may follow a round trip later (the chocobo rental).
                    if (current.IsMounted || state.LastFromEvent) state.Departing = MountAppearance.None;
                    else StartDismount(entity, state.Last, state, now, isLocalPlayer && !Requested(entity.ServerId, now));
                }
                state.Last = current;
                state.LastFromEvent = eventMount.HasValue;

                if (current.IsMounted) return new MountFrame(current, true);
                if (!state.Departing.IsMounted) return MountFrame.None;

                float ticks = (float)((now - state.DepartStart) / (double)Stopwatch.Frequency * EntityAnimationState.RoutineTicksPerSecond);
                var profile = state.Profile;
                bool riderSeated = state.Departing.RidesChocobo && !state.RiderLeft && ticks < state.RiderTicks;
                if (riderSeated && moving)
                {
                    // Walking off ends the rider's dismount pose: its clips belong to the riding pack, not the body on foot.
                    state.RiderLeft = true;
                    riderSeated = false;
                    entity.Animation.EnqueueAction(new ActionRequest
                    {
                        ActorId = entity.ServerId,
                        Motion = ActionMotion.EventMotionStop,
                        Routine = state.Profile == KnockedOff ? KnockedOffRoutine : DismountRoutine,
                        ReceivedTimestamp = Stopwatch.GetTimestamp(),
                    });
                }
                if (ticks >= profile.TotalTicks && !riderSeated)
                {
                    state.Departing = MountAppearance.None;
                    return MountFrame.None;
                }
                return new MountFrame(state.Departing, riderSeated, Departing: true, Forward(profile, ticks), Alpha(profile, ticks));
            }
        }

        /// <summary>How far ahead of its rider a leaving mount is <paramref name="ticks"/> into its <c>coff</c>.</summary>
        public static float Forward(in DepartProfile profile, float ticks) =>
            profile.MoveYalms * Math.Clamp((ticks - profile.MoveStart) / profile.MoveTicks, 0f, 1f);

        /// <summary>A leaving mount's opacity <paramref name="ticks"/> into its <c>coff</c>.</summary>
        public static float Alpha(in DepartProfile profile, float ticks) =>
            ticks >= profile.TotalTicks ? 0f : 1f - Math.Clamp((ticks - profile.FadeStart) / profile.FadeTicks, 0f, 1f);

        /// <summary>
        /// Plays a chocobo dig (S2C 0x02F) on <paramref name="entity"/>: <c>chor</c> on the rider and on its chocobo, the
        /// rider's with a <see cref="DigTicks"/> control lock (the local player cannot move or turn until the dig has played).
        /// Both keep the body while moving (<see cref="ActionRequest.KeepsBodyWhileMoving"/>), so the dig plays in full.
        /// Nothing plays for a player not riding a chocobo.
        /// </summary>
        public static void PlayDig(WorldEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            if (!entity.Mount.RidesChocobo) return;
            Play(entity.Animation, entity.ServerId, DigRoutine, DigTicks, keepsBody: true);
            Play(entity.MountAnimation, entity.ServerId, DigRoutine, keepsBody: true);
        }

        private static bool Requested(uint serverId, long now) =>
            DismountRequests.TryRemove(serverId, out long asked) && (now - asked) / (double)Stopwatch.Frequency <= DismountRequestSeconds;

        private static void StartDismount(WorldEntity entity, in MountAppearance mount, State state, long now, bool knockedOff)
        {
            state.Departing = mount;
            state.DepartStart = now;
            state.RiderLeft = false;
            state.Profile = knockedOff ? KnockedOff : mount.RidesChocobo ? Chocobo : OtherMount;
            state.RiderTicks = knockedOff ? ChocoboRiderKnockedOffTicks : ChocoboRiderDismountTicks;
            string routine = knockedOff ? KnockedOffRoutine : DismountRoutine;
            if (mount.RidesChocobo) Play(entity.Animation, entity.ServerId, routine);
            Play(entity.MountAnimation, entity.ServerId, routine);
        }

        private static void Play(EntityAnimationState animation, uint serverId, string routine, int controlLockTicks = 0, bool keepsBody = false) =>
            animation.EnqueueAction(new ActionRequest
            {
                ActorId = serverId,
                Motion = ActionMotion.EventMotion,
                Routine = routine,
                TargetId = serverId,
                ReceivedTimestamp = Stopwatch.GetTimestamp(),
                ControlLockTicks = controlLockTicks,
                KeepsBodyWhileMoving = keepsBody,
            });
    }
}
