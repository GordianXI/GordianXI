// src/Gordian.Engine/Capture/CaptureRow.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Gordian.Core.Animation;
using Gordian.Engine.Events;
using Gordian.Engine.Timing;

namespace Gordian.Engine.Capture
{
    /// <summary>What a timeline start or end is about (spec "Timeline": <c>kind</c>).</summary>
    public enum CaptureItemKind : byte
    {
        /// <summary>
        /// A routine the script or server asked for: a motion routine on the body (0x2C / 0x5B / 0x66, S2C 0x038), or a task of
        /// the event's main scheduler (0x45) or a zone scheduler.
        /// </summary>
        Routine,

        /// <summary>A body animation from the DATs: a routine's step, or the stance by itself.</summary>
        Clip,

        /// <summary>An actor effect (an event's 0x2C routine effects, S2C 0x038 / 0x03A).</summary>
        Effect,
    }

    /// <summary>
    /// A start on an event actor: the entity (server id) and its name, what started and its name; for a clip, the routine
    /// that plays it (null: the stance by itself), whether it loops and its blend-in (60 Hz frames, null when the DAT gives
    /// none); the length in 60 Hz frames (0: unknown).
    /// </summary>
    public readonly record struct CaptureStart(uint Entity, string EntityName, CaptureItemKind Kind, string Name, string? Routine = null,
        bool Loops = false, int Length = 0, int? BlendIn = null);

    /// <summary>What a press confirms: a line (<c>advance</c>) or a query row (<c>choice</c>).</summary>
    public enum CapturePressKind : byte
    {
        /// <summary>Confirm on a waiting line.</summary>
        Advance,

        /// <summary>Confirm on a query row.</summary>
        Choice,
    }

    /// <summary>A press on a frame: its kind, the shown row (1-based) for a choice, and whether the timeout forced it.</summary>
    public readonly record struct CapturePress(CapturePressKind Kind, int? Value, bool Forced);

    /// <summary>The gate on a frame: its state and what holds it.</summary>
    public readonly record struct CaptureGateRow(CaptureGateState State, IReadOnlyList<string> HeldBy);

    /// <summary>An end on an event actor, written <c>finished</c>, <c>replaced</c> or <c>stopped</c>.</summary>
    public readonly record struct CaptureEnd(uint Entity, CaptureItemKind Kind, string Name, MotionEndReason Why);

    /// <summary>A looping clip finishing a cycle: <paramref name="Count"/> cycles since it started.</summary>
    public readonly record struct CaptureLoop(uint Entity, string Name, int Count);

    /// <summary>An event packet: <c>in</c> 0x032-0x034, <c>out</c> 0x05B / 0x05C.</summary>
    public readonly record struct CapturePacket(bool Inbound, ushort Id);

    /// <summary>
    /// One frame of the timeline (cutscene capture spec, "Timeline"), as the collector builds it; the App adds the present
    /// time when it writes the row (<see cref="WriteJson"/>). Fields that would be empty are left out of the JSON.
    /// </summary>
    public sealed class CaptureRow
    {
        /// <summary>Frame number, counted from arming (never reset while armed).</summary>
        public long Frame { get; init; }

        /// <summary>
        /// The 60 Hz frames this frame's update advanced the game by (<see cref="GameFrameClock"/>): 2 on time, more on a late
        /// frame. Not a timeline field; <c>run.json</c> lists the late frames.
        /// </summary>
        public int StepFrames { get; init; } = GameFrameClock.MinStepFrames;

        /// <summary>Zone id.</summary>
        public int Zone { get; init; }

        /// <summary>The running event: id, owner (server id) and the event clock (60 Hz), or null.</summary>
        public (int Id, uint Actor, long Clock)? Event { get; init; }

        /// <summary>An event whose tick 0 was on this frame.</summary>
        public int? EventBegin { get; init; }

        /// <summary>An event that ended on this frame, and why (<c>finished</c>, <c>server</c>, <c>player</c>).</summary>
        public (int Id, EventEndReason Why)? EventEnd { get; init; }

        /// <summary>Event packets sent or received since the last frame, each outbound one once (<c>packets</c>).</summary>
        public IReadOnlyList<CapturePacket> Packets { get; init; } = Array.Empty<CapturePacket>();

        /// <summary>Routines, clips and effects that started on this frame on an event actor (<c>starts</c>).</summary>
        public IReadOnlyList<CaptureStart> Starts { get; init; } = Array.Empty<CaptureStart>();

        /// <summary>Routines and clips that ended on this frame on an event actor (<c>ends</c>).</summary>
        public IReadOnlyList<CaptureEnd> Ends { get; init; } = Array.Empty<CaptureEnd>();

        /// <summary>Looping clips that finished a cycle on this frame (<c>loops</c>).</summary>
        public IReadOnlyList<CaptureLoop> Loops { get; init; } = Array.Empty<CaptureLoop>();

        /// <summary>While an event runs, whether its camera moves (<c>moving</c>) or not (<c>still</c>); else null.</summary>
        public bool? CameraMoving { get; init; }

        /// <summary>Entities the event walks or turns.</summary>
        public IReadOnlyList<uint> Moving { get; init; } = Array.Empty<uint>();

        /// <summary>The screen fade running (<c>out</c> or <c>in</c>), or none.</summary>
        public ScreenFade Fade { get; init; }

        /// <summary>The dialog while an event runs: state, message, query rows.</summary>
        public (CaptureDialogState State, int? Message, IReadOnlyList<string> Options)? Dialog { get; init; }

        /// <summary>The gate while the dialog is a prompt or a query: state and what holds it.</summary>
        public CaptureGateRow? Gate { get; init; }

        /// <summary>A press on this frame: <c>advance</c> or <c>choice</c> (with the shown row, 1-based), and whether the timeout forced it.</summary>
        public CapturePress? Press { get; init; }

        /// <summary>Whether this frame waits for an outside answer (a query with no answer left: <c>choice</c>).</summary>
        public bool Pause { get; init; }

        /// <summary>The stamp text drawn on this frame, or null when the stamp is off.</summary>
        public string? Stamp { get; init; }

        /// <summary>Writes the row as one JSON object, with <paramref name="presentMicroseconds"/> from the run's first present.</summary>
        public void WriteJson(Utf8JsonWriter json, long presentMicroseconds)
        {
            ArgumentNullException.ThrowIfNull(json);
            json.WriteStartObject();
            json.WriteNumber("frame", Frame);
            json.WriteNumber("present_us", presentMicroseconds);
            json.WriteNumber("zone", Zone);
            if (Event is { } running)
            {
                json.WriteStartObject("event");
                json.WriteNumber("id", running.Id);
                json.WriteString("actor", Hex(running.Actor));
                json.WriteNumber("clock", running.Clock);
                json.WriteEndObject();
            }
            if (EventBegin is { } begin)
            {
                json.WriteStartObject("event_begin");
                json.WriteNumber("id", begin);
                json.WriteEndObject();
            }
            if (EventEnd is { } end)
            {
                json.WriteStartObject("event_end");
                json.WriteNumber("id", end.Id);
                json.WriteString("why", EndText(end.Why));
                json.WriteEndObject();
            }
            if (Packets.Count > 0)
            {
                json.WriteStartArray("packets");
                foreach (var packet in Packets)
                {
                    json.WriteStartObject();
                    json.WriteString("dir", packet.Inbound ? "in" : "out");
                    json.WriteString("id", $"0x{packet.Id:X3}");
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            if (Starts.Count > 0)
            {
                json.WriteStartArray("starts");
                foreach (var start in Starts)
                {
                    json.WriteStartObject();
                    json.WriteString("entity", Hex(start.Entity));
                    if (start.EntityName.Length > 0) json.WriteString("entity_name", start.EntityName);
                    json.WriteString("kind", KindText(start.Kind));
                    json.WriteString("name", start.Name);
                    if (start.Kind == CaptureItemKind.Clip)
                    {
                        if (start.Routine != null) json.WriteString("routine", start.Routine);
                        json.WriteBoolean("loops", start.Loops);
                        if (start.BlendIn is { } blendIn) json.WriteNumber("blend_in", blendIn);
                    }
                    if (start.Length > 0) json.WriteNumber("length", start.Length);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            if (Ends.Count > 0)
            {
                json.WriteStartArray("ends");
                foreach (var ended in Ends)
                {
                    json.WriteStartObject();
                    json.WriteString("entity", Hex(ended.Entity));
                    json.WriteString("kind", KindText(ended.Kind));
                    json.WriteString("name", ended.Name);
                    json.WriteString("why", ended.Why switch
                    {
                        MotionEndReason.Finished => "finished",
                        MotionEndReason.Stopped => "stopped",
                        _ => "replaced",
                    });
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            if (Loops.Count > 0)
            {
                json.WriteStartArray("loops");
                foreach (var loop in Loops)
                {
                    json.WriteStartObject();
                    json.WriteString("entity", Hex(loop.Entity));
                    json.WriteString("name", loop.Name);
                    json.WriteNumber("count", loop.Count);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            if (CameraMoving is { } cameraMoving) json.WriteString("camera", cameraMoving ? "moving" : "still");
            if (Moving.Count > 0)
            {
                json.WriteStartArray("moving");
                foreach (uint id in Moving) json.WriteStringValue(Hex(id));
                json.WriteEndArray();
            }
            if (Fade != ScreenFade.None) json.WriteString("fade", Fade == ScreenFade.Out ? "out" : "in");
            if (Dialog is { } dialog)
            {
                json.WriteStartObject("dialog");
                json.WriteString("state", dialog.State switch
                {
                    CaptureDialogState.Showing => "showing",
                    CaptureDialogState.Prompt => "prompt",
                    CaptureDialogState.Choice => "choice",
                    _ => "none",
                });
                if (dialog.Message is { } message) json.WriteNumber("message", message);
                if (dialog.Options.Count > 0)
                {
                    json.WriteStartArray("options");
                    foreach (string option in dialog.Options) json.WriteStringValue(option);
                    json.WriteEndArray();
                }
                json.WriteEndObject();
            }
            if (Gate is { } gate)
            {
                json.WriteStartObject("gate");
                json.WriteString("state", gate.State switch
                {
                    CaptureGateState.Open => "open",
                    CaptureGateState.Waiting => "waiting",
                    _ => "closed",
                });
                if (gate.HeldBy.Count > 0)
                {
                    json.WriteStartArray("held_by");
                    foreach (string hold in gate.HeldBy) json.WriteStringValue(hold);
                    json.WriteEndArray();
                }
                json.WriteEndObject();
            }
            if (Press is { } press)
            {
                json.WriteStartObject("press");
                json.WriteString("kind", press.Kind == CapturePressKind.Choice ? "choice" : "advance");
                if (press.Value is { } value) json.WriteNumber("value", value);
                json.WriteBoolean("forced", press.Forced);
                json.WriteEndObject();
            }
            if (Pause)
            {
                json.WriteStartObject("pause");
                json.WriteString("reason", "choice");
                json.WriteEndObject();
            }
            if (Stamp != null) json.WriteString("stamp", Stamp);
            json.WriteEndObject();
        }

        /// <summary>An event end's reason as the timeline and <c>run.json</c> write it.</summary>
        public static string EndText(EventEndReason why) => why switch
        {
            EventEndReason.Server => "server",
            EventEndReason.Player => "player",
            _ => "finished",
        };

        /// <summary>A server id as the timeline writes it: <c>0x010E7001</c>.</summary>
        public static string Hex(uint id) => "0x" + id.ToString("X8", CultureInfo.InvariantCulture);

        private static string KindText(CaptureItemKind kind) => kind switch
        {
            CaptureItemKind.Clip => "clip",
            CaptureItemKind.Effect => "effect",
            _ => "routine",
        };
    }
}
