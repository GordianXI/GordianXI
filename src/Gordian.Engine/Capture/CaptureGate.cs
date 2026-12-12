// src/Gordian.Engine/Capture/CaptureGate.cs
using System;
using System.Collections.Generic;
using Gordian.Engine.Events;

namespace Gordian.Engine.Capture
{
    /// <summary>The advance gate's state on a frame whose dialog waits (<c>docs/events/capture-mode.md</c>).</summary>
    public enum CaptureGateState : byte
    {
        /// <summary>Something on screen has not settled.</summary>
        Closed,

        /// <summary>Everything has settled (latched until the prompt goes).</summary>
        Open,

        /// <summary>A query is open and no answer is left: the capture waits for <c>/capture choose N</c>.</summary>
        Waiting,
    }

    /// <summary>
    /// What the gate decided on one frame: whether it was checked (the dialog was a prompt or a query), its state and what
    /// held it, whether it opened on this frame, whether the frame waits for an outside answer, and whether the next frame
    /// presses (and whether that press is forced by the timeout).
    /// </summary>
    public readonly record struct CaptureGateFrame(
        bool Checked,
        CaptureGateState State,
        IReadOnlyList<string> HeldBy,
        bool OpenedNow,
        bool Pause,
        bool PressNext,
        bool ForcedNext);

    /// <summary>
    /// The advance gate (cutscene capture spec, "The advance gate", as of 2026-12-09): checked on every frame whose event
    /// dialog is a prompt or a query, and open on every frame nothing on screen holds it. Anything that starts before the
    /// press closes it again, and when it reopens the hold starts over: in gated mode the capture presses on the frame after
    /// the gate has been open for <see cref="CaptureSettings.HoldFrames"/> frames in a row (at least 1). <c>hold N</c>
    /// presses N frames after the prompt appears and <c>manual</c> never presses, the gate still computed. A gate still
    /// closed <see cref="TimeoutFrames"/> frames after the prompt appeared presses anyway, forced; a query with no answer left
    /// waits and is never forced. A press that did not take (the same prompt still waiting <see cref="RetryFrames"/> frames
    /// after it went out, <see cref="PressSent"/>) is repeated.
    /// <para>
    /// The settle rules for one thing on screen are the static helpers (<see cref="IsLoopSettled"/>,
    /// <see cref="IsEffectSettled"/>); the timeline turns what it sees into the list of holds this class takes.
    /// </para>
    /// </summary>
    public sealed class CaptureGate
    {
        /// <summary>Frames from the prompt appearing after which a closed gate presses anyway (30 s at 30 fps).</summary>
        public const int TimeoutFrames = 900;

        /// <summary>Frames after a press with the same prompt still waiting before it is pressed again.</summary>
        public const int RetryFrames = 60;

        /// <summary>
        /// The least time, in 60 Hz ticks, a looping clip or a running effect holds the gate (2 s): a loop settles at its first
        /// loop end at or after max(one cycle, this), an effect after running this long.
        /// </summary>
        public const int SettleTicks = 120;

        private bool _active;
        private CaptureDialogState _dialog;
        private int? _message;
        private int _promptFrames;
        private int _openSince = -1;
        private bool _pressPlanned;
        private int _pressedAt = -1;

        /// <summary>
        /// Whether a looping clip has settled: its last completed loop ended at least max(one cycle,
        /// <see cref="SettleTicks"/>) into the clip (<paramref name="lastLoopEndTicks"/>, 0 when none has).
        /// </summary>
        public static bool IsLoopSettled(int cycleTicks, int lastLoopEndTicks) =>
            lastLoopEndTicks > 0 && lastLoopEndTicks >= Math.Max(cycleTicks, SettleTicks);

        /// <summary>Whether an effect started during the event has settled: ended, or running for 2 s.</summary>
        public static bool IsEffectSettled(bool ended, double ageTicks) => ended || ageTicks >= SettleTicks;

        /// <summary>
        /// Takes one frame: the dialog after the frame's update, its message, what holds the gate (empty: everything has
        /// settled), the advance settings, and whether a query answer is queued (or being given).
        /// </summary>
        public CaptureGateFrame Update(CaptureDialogState dialog, int? message, IReadOnlyList<string> holds, CaptureAdvanceMode mode,
            int holdFrames, int modeHoldFrames, bool answerQueued)
        {
            ArgumentNullException.ThrowIfNull(holds);
            if (dialog is not (CaptureDialogState.Prompt or CaptureDialogState.Choice))
            {
                Reset();
                return new CaptureGateFrame(false, CaptureGateState.Closed, Array.Empty<string>(), false, false, false, false);
            }
            if (!_active || dialog != _dialog || message != _message)
            {
                Reset();
                _active = true;
                _dialog = dialog;
                _message = message;
            }
            else
            {
                _promptFrames++;
            }

            bool waiting = dialog == CaptureDialogState.Choice && !answerQueued;
            bool open = holds.Count == 0;
            bool openedNow = false;
            if (!open) _openSince = -1;
            else if (_openSince < 0)
            {
                _openSince = _promptFrames;
                openedNow = true;
            }

            int next = _promptFrames + 1;
            // The same prompt still waiting a while after the press went out: that press did not take.
            if (_pressPlanned && _pressedAt >= 0 && next >= _pressedAt + RetryFrames)
            {
                _pressPlanned = false;
                _pressedAt = -1;
            }
            bool press = false, forced = false;
            if (!waiting && !_pressPlanned)
            {
                switch (mode)
                {
                    case CaptureAdvanceMode.Gated:
                        if (open) press = next >= _openSince + Math.Max(1, holdFrames);
                        else if (next >= TimeoutFrames) press = forced = true;
                        break;
                    case CaptureAdvanceMode.Hold:
                        press = next >= Math.Max(1, modeHoldFrames);
                        break;
                }
                _pressPlanned = press;
            }

            var state = waiting ? CaptureGateState.Waiting : open ? CaptureGateState.Open : CaptureGateState.Closed;
            return new CaptureGateFrame(true, state, open ? Array.Empty<string>() : holds, openedNow, waiting, press, forced);
        }

        /// <summary>The planned press went out on this frame (after its <see cref="Update"/>): it is repeated if the prompt stays.</summary>
        public void PressSent()
        {
            if (_active && _pressPlanned) _pressedAt = _promptFrames;
        }

        private void Reset()
        {
            _active = false;
            _promptFrames = 0;
            _openSince = -1;
            _pressPlanned = false;
            _pressedAt = -1;
        }
    }
}
