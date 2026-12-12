// src/Gordian.Engine/Events/EventDialogController.Capture.cs
using System;
using System.Collections.Generic;
using Gordian.Core.World;

namespace Gordian.Engine.Events
{
    /// <summary>Why an event ended, as the cutscene capture's timeline reports it.</summary>
    public enum EventEndReason : byte
    {
        /// <summary>The script ran to its end.</summary>
        Finished,

        /// <summary>The server cancelled it (S2C 0x052 cancel), or a zone change or a new event dropped it.</summary>
        Server,

        /// <summary>The player cancelled a query or a line the event let them cancel.</summary>
        Player,
    }

    /// <summary>What the event's dialog shows, as the cutscene capture's timeline reports it.</summary>
    public enum CaptureDialogState : byte
    {
        /// <summary>No line or query is open.</summary>
        None,

        /// <summary>A line is shown that closes by itself (a timed message).</summary>
        Showing,

        /// <summary>A line is fully shown and waits for the player.</summary>
        Prompt,

        /// <summary>A query (choice menu) is open.</summary>
        Choice,
    }

    /// <summary>
    /// The event dialog as one frame of the capture sees it: its state, the message number when known, and for a query its
    /// shown rows and the row under the cursor (0-based, among the shown rows).
    /// </summary>
    public readonly record struct CaptureDialog(CaptureDialogState State, int? Message, IReadOnlyList<string> Options, int CursorRow);

    /// <summary>
    /// What the cutscene capture (<c>Gordian.Engine.Capture</c>, <c>docs/events/capture-mode.md</c>) reads from the running
    /// event: its start and end, its dialog, and the entities taking part. Read on the game tick thread, or while the game
    /// tick waits for the frame (the capture locks the two 1:1).
    /// </summary>
    public sealed partial class EventDialogController
    {
        /// <summary>The message the running event showed last (a line or a query), or null.</summary>
        private int? _dialogMessageId;

        /// <summary>Whether the line shown last waits for the player (a prompt) rather than closing by itself.</summary>
        private bool _dialogPrompt;

        /// <summary>Raised on the game tick when an event's script starts running (the frame of its tick 0).</summary>
        public event Action<EventScene, CutsceneEventInfo>? EventBegan;

        /// <summary>Raised on the game tick when the running event ends, with why.</summary>
        public event Action<CutsceneEventInfo, EventEndReason>? EventEnded;

        /// <summary>The running event's scene, or null.</summary>
        public EventScene? RunningScene => _scene;

        /// <summary>The running event's start packet, or null.</summary>
        public CutsceneEventInfo? RunningEvent => _scene != null ? _info : null;

        /// <summary>The dialog of the running event now (<see cref="CaptureDialogState.None"/> when no event runs).</summary>
        public CaptureDialog CaptureDialog
        {
            get
            {
                var scene = _scene;
                if (scene == null) return new CaptureDialog(CaptureDialogState.None, null, Array.Empty<string>(), 0);
                if (_queryMenu is { QueryOptions: { Count: > 0 } options } menu)
                {
                    var texts = new string[options.Count];
                    for (int i = 0; i < options.Count; i++) texts[i] = options[i].Text;
                    int row = Math.Clamp(menu.FirstRow + menu.SelectedButtonId - 1, 0, options.Count - 1);
                    return new CaptureDialog(CaptureDialogState.Choice, _dialogMessageId, texts, row);
                }
                if (!scene.IsWaitingForConfirm) return new CaptureDialog(CaptureDialogState.None, _dialogMessageId, Array.Empty<string>(), 0);
                return new CaptureDialog(_dialogPrompt ? CaptureDialogState.Prompt : CaptureDialogState.Showing, _dialogMessageId,
                    Array.Empty<string>(), 0);
            }
        }

        /// <summary>
        /// Adds the running event's actors to <paramref name="into"/>: the entities taking part (<see cref="WorldEntity.IsInEvent"/>)
        /// and the player. Nothing when no event runs.
        /// </summary>
        public void CollectEventActors(List<WorldEntity> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            if (_scene == null) return;
            foreach (var entity in _participants) into.Add(entity);
            if (_player is { } player && _world is { } world && world.TryGetByServerId(player.ServerId, out var self) && !into.Contains(self))
                into.Add(self);
        }

        /// <summary>
        /// Whether the event walks or turns <paramref name="entity"/> toward a point it set: a pose with a walking speed, or a
        /// scripted turn still running.
        /// </summary>
        public bool IsEventMoving(WorldEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            if (entity.EventPose is { Speed: > 0 }) return true;
            return _scene is { } scene && scene.IsTurning(entity.ServerId);
        }
    }
}
