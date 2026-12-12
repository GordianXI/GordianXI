# Cutscene capture mode

A hidden test mode that records an event (a cutscene or an NPC conversation) frame by frame: the video, the client's own audio, a timeline with one row per frame, a text stamp drawn on every frame, and presses that advance the event only once everything on screen has settled. It implements the shared cutscene capture spec (version 0, 2026-12-08). A plugin for the retail client implements the same spec, and a comparison tool lines the two recordings up by event clock. The goal is frame-exact evidence: more than 3 frames off at 30 fps counts as a failure.

Nothing in the settings turns it on. It exists only when the client starts with `--capture`. [#981](https://github.com/GordianXI/GordianXI/issues/981) tracks moving it behind a Developer tools setting, with a `FeatureRestrictions` check, since it advances dialog by itself.

Code: `Gordian.Engine.Capture` (clock, timeline, gate, stamp text, run windows, `/capture`), `EventDialogController.Capture.cs` (what the timeline reads from the running event), `EntityAnimationState.Trace.cs` in Core (the motion trace), and `Gordian.App.Capture` plus `CaptureReadback`, `CaptureStampOverlay` in the App (pacing, readback, encoder, files).

## Turning it on

| Argument | Meaning | Default |
|---|---|---|
| `--capture` | Capture mode on (armed unless `--capture-arm off`) | off |
| `--capture-out DIR` | Where run directories go | `captures` in the data folder |
| `--capture-ffmpeg PATH` | The encoder | `ffmpeg` on the PATH |
| `--capture-mode gated\|hold:N\|manual` | How a waiting line is advanced | `gated` |
| `--capture-hold N` | Frames between the gate opening and the press | 15 |
| `--capture-choices 2,1` | Answers for the queries, in order | none |
| `--capture-stamp on\|off` | The stamp | on |
| `--capture-lossless` | Lossless FFV1 video instead of near-lossless H.264 | off |
| `--capture-arm on\|off` | Armed at start | on |
| `--capture-pre S`, `--capture-post S`, `--capture-grace S` | The run window (below) | 2, 2, 10 |

It needs ffmpeg 5.1 or newer (for `-fps_mode`) built with libx264. A capture option without `--capture` does nothing. The run folder is created at start; when it cannot be, the log says so and no run is recorded. The settings options are the `/capture` commands of the same name and take the same values (`--capture-arm off` is `disarm`, `--capture-lossless` is `lossless on`). A value the command refuses is logged and left at its default. `pre` is at most 10 s (`CaptureSettings.MaxPreSeconds`): the pre-roll holds that many seconds of full frames in memory.

`/capture` exists only in capture mode; without `--capture` it answers like an unknown command (nothing) and is not in `/commands`. `/capture` or `/capture status` prints whether capture is armed, the run in progress and its frame count, the runs finished, the last event and the settings. The rest: `arm`, `disarm`, `mode gated|hold N|manual`, `hold N`, `choices 2,1`, `choose N` (adds an answer, for a query that waits), `stamp on|off`, `lossless on|off` (from the next run), `pre S`, `post S`, `grace S`.

## Frames and the game clock

The spec asks for 30 fps and one game update per presented frame. GordianXI normally steps the game 30 times a second on the game loop's own schedule ([the game clock](vm.md#the-game-clock), #964), runs input on the UI thread from a 16 ms timer, and draws on a render thread per viewport at the display's rate. Skeletal animation advances inside the render pass, and the event camera and fades are sampled at render time, on the game clock carried on between steps.

In capture mode the first main viewport to render drives the game (`CaptureDriver`):

1. It waits for the frame's slot (`FrameSlotSchedule`, the game loop's). Slots are 1/30 s apart on a fixed schedule, so frames average exactly 30 fps, the 33.3 ms retail targets (retail overshoots by up to about 1 ms). A frame that misses a whole slot restarts the schedule from now. VSync is off, and the viewport never drops to the background rate.
2. It steps the game clock (`GameFrameClock`, the process's one, which the game loop steps otherwise) the way retail was measured to (the spec's "Frame rate", 2026-12-08: 7,649 updates of a 4.5-minute event, reproduced to 99.5%). The step is the mean of the four previous frame durations, present to present, the frame being stepped not included, times 60, truncated, at least 2. Nothing is carried, so the game falls behind real time whenever frames run long. One long frame raises the next four steps: a 200 ms hitch gives four steps of 4 (`GameFrameClockTests`). A frame that does not reach the capture's present (the lobby, a black screen) ends where the next frame starts. The step is capped at 600 (10 s).
3. It runs one game step (every session's `StepGame`: the event VM) and then one input-loop tick (every session's update) on the UI thread with that step, and waits for them. The game loop and the 16 ms timer leave the sessions alone while a viewport drives. The tick stays on the UI thread, so key events and slash commands are still handled in order with it. The wait is cancellable, so closing the viewport cannot deadlock.
4. It renders with the same step: the renderer's `deltaSeconds` is the step, not the measured interval.

The input tick is not clamped the way the 16 ms timer's is (100 ms). A step after a long frame can be up to 600 ticks, and the whole of it goes to the session update, the event VM included, as on retail; the clamp would leave the VM's clock behind the game clock the timeline stamps.

The same game clock replaces the wall clock for:

- the event VM's frame delay. The update's `TimeSpan` is the step rounded up to a whole 100 ns tick (`GameFrameClock.StepTime`), so the VM's `elapsed * 60` is never below the whole frames and a wait never ends a frame late;
- the event camera, fades, flashes, blur and scene sounds (`EventPresentation`);
- actor colour fades and actor effects (`ActorColorTrack`);
- the door leaves an event's (or the server's) `open` / `clos` moves, and the zone loading screen's fade between chained events;
- generators, particles and routine effects, which advance by the renderer's `deltaSeconds`: the step (clamped to 15 60 Hz frames a frame, as outside capture mode);
- the animation's frame-time claim (`EntityAnimationState.ClaimFrameTime`). Each frame then gives every body exactly the game's step. A claim within 10 µs of the step counts as the whole step. Another viewport open at the same time (a pop-out, a second session) draws at its own rate, its scene pass moving by the game clock's change since its last frame (nothing between steps, then the step); the first viewport to draw a body after a step claims the whole step for it, so the body still moves by the game's step (`SceneClock.StepsPerFrame`). In normal play a claim is at most the viewport's own frame delta, so a body drawn again after a gap is not caught up.

All of these read Core's `SceneClock`. In normal play it is the game clock carried on between steps (`GameFrameClock.SecondsAt`); capture mode sets it to the stepped reading with nothing carried on, so each frame renders exactly the game's step.

Other wall-clock readers are left alone, in normal play too: remote characters' motion playback, and the animation's stale-action, catch-up and motion-bank waits, which compare against the wall-clock times requests carry. The game clock falls behind the wall clock as frames run long, so only the frame claim reads it.

Present times stay real: `present_us` is the time `Present` returned, relative to the run's first frame.

## Timeline

`timeline.jsonl` has a header line, then one row per frame, with empty fields left out. Frame numbers count from arming and never reset while armed. A run's first frame is therefore not 0: `run.json` gives `first_frame`, and video frame index = `frame - first_frame`.

| Field | Where GordianXI gets it |
|---|---|
| `zone` | `WorldState.CurrentZoneId` |
| `event` | The running `EventScene`: id is the start packet's `EventPara`, `actor` its `UniqueNo`, `clock` is `EventScene.ClockFrames` rounded |
| `event_begin` | `EventDialogController.EventBegan`, raised on the frame the event begins (tick 0); the script runs its first tick on the next frame ([#989](https://github.com/GordianXI/GordianXI/issues/989), [vm.md](vm.md)) |
| `event_end` | `EventEnded`: `finished` when the script ends, `player` when the player cancelled (query or line), `server` when the server cancelled or a zone change or new event dropped it |
| `packets` | `PacketInspected` on the session: 0x032-0x034 in, 0x05B / 0x05C out. A packet that arrives between frames goes in the next frame's row. An outbound sub-packet is logged by its module and again with each datagram that carries it until acknowledged, so a copy of one of the last eight, with the same payload, is dropped. |
| `starts`, `ends` (kind `routine`), `starts`, `ends`, `loops` (kind `clip`) | The motion trace on each event actor's `EntityAnimationState`, reported from the render pass. Each entry has `entity`, `entity_name`, `kind` and `name`; a clip names the `routine` that plays it, if any, and says whether it `loops` |
| `starts`, `ends` (kind `routine`) | Also `EventScene.TaskTrace`: tasks of the main scheduler (0x45 family) and zone schedulers, started, replaced, stopped (0x52) or run out |
| `starts` (kind `effect`) | `WorldState.ActorEffectPosted` for an event actor: an event's 0x2C routine effects, S2C 0x038 / 0x03A. GordianXI does not know when an effect ends, so effects have no `ends` |
| `camera` | `EventPresentation.IsCameraMovingAt`: the shot on screen is a route of more than one key, or a one-key move from the previous pose, that has not reached its end |
| `moving` | An actor whose event pose has a walking speed, or with a scripted turn still running (`EventScene.IsTurning`) |
| `fade` | `EventPresentation.FadeAt`: a scene fade (`fdo?` / `fdi?`), else a white fade, in progress |
| `dialog` | `EventDialogController.CaptureDialog`: `prompt` for a line with a prompt waiting, `showing` for a timed line, `choice` for an open query with its shown rows as `options`. The message number comes from the last line or query |
| `gate`, `press`, `pause` | The gate (below) |
| `stamp` | The stamp text drawn on the frame |

The event clock is what the script's timing counted. Tick 0, the frame the event begins, reads 0, and each later tick adds that tick's frame delay, the value its waits subtract (the script's first tick, on the frame after, subtracts nothing). At 30 fps it moves 2 a frame, and a late frame shows as a bigger step.

Event actors are the entities taking part in the event (`WorldEntity.IsInEvent`: every entity with a block in the event) plus the player.

### The motion trace

The spec separates what the script asks for from what the body plays. A **routine** is a motion routine the script or server asks for (`tlk0`, `oro1`, `kesu`). A **clip** is a body animation from the DATs, either a routine's step or the stance by itself (an idle restarting).

`EntityAnimationState.AttachTrace` reports both as they happen, on the thread that advances the animation:

- **Routines** start in `StartAction`. A routine that plays once ends in `EndAction`, when the body returns to its stance (the idle restarting). A routine whose last clip loops until replaced (`tlk0`) or for a chant's length ends when its one pass is over (`OnePassTicks`), its clip looping on.
- **A routine's clips** start in `EnterSegment`, one per step.
- **Stance and locomotion clips** are compared after each advance.
- **When a clip starts and ends** follows the spec's "Clip" (2026-12-09), which settled what the two recorders had defined differently. A clip starts on the first frame it moves the body: the frame its blend-in begins. For a routine's step that is the step's start, and its `starts` entry gives the step's `blend_in` (60 Hz ticks). The idle after a gesture starts on the frame its blend from the gesture begins, which in GordianXI is the frame the routine ends. Its `blend_in` is the routine's last step's blend-out as the DAT gives it; GordianXI blends at least 3 ticks (0.05 s) when that is shorter. A stance change with no DAT blend (the engine's own 0.18 s between stance clips) has no `blend_in`.
- **Ends** come with a reason: `finished`, `replaced` when something else took the body first, `stopped` for a stop request, an interrupt, a move, a death or a new model. A routine's step that plays once is `finished` on the frame the routine clock reaches the step's start plus its duration (the clip's own length when the DAT gives the step none). That holds even when the next step takes over on the same frame: `tlk0`'s `ta00` at tick 53, `oro0`'s `or00` at 72. The body then holds the step's last pose until the next step or the routine's end. A stance clip that plays once (a transition) finishes at its own length.
- **Several in one frame** are all seen, since the trace reports from the code that starts and ends them.
- **Attaching** returns the routine and clip already playing, with the clip's completed loops, so an idle that started long before the event counts as settled.

- **Names.** A routine's name is `MotionRoutine.Name`, the four characters the DAT spells. A clip is reported by its part-0 DAT name. GordianXI joins a clip's body-region parts (`idl0`, `idl1`, `idl2`; `or20`, `or21`, `or22`) into one clip named by the stem (`idl`, `or2`). The trace reports such a joined clip as the stem plus `0` (`idl0`, `or20`). That name is derived.
- **Length.** A routine's is its whole length, `EntityAnimationState.OnePassTicks`, the same value the event VM gives when run offline against the retail DATs. A routine's clip gives its step's duration (one cycle of the clip at the step's speed for a looping step). A clip no routine started (the idle) gives its cycle. Scheduler tasks give their frames; actor effects give none.
- **Routines the script didn't name** (a work schedule `@scd`, a weapon draw `in 0`, a server's S2C 0x038 routine on an actor) are reported too, by their own names. GordianXI turns an actor after a look-at procedurally, with no routine, so nothing is reported for that turn.
- **A clip loops** when its step loops until replaced (loop count 0) or repeats (a chant), or for the stance.

## The advance gate

`CaptureGate` is checked on every frame whose dialog is `prompt` or `choice`, after the frame's update and scene pass. It is open on every frame nothing holds it. Anything that starts before the press (an effect, a routine, an idle restarting) closes it again, and when it reopens the hold starts over (the spec's gate rules). `held_by` lists, in this order:

- `routine pending 0xID name`: an event gesture asked for but not started on the body.
- `routine 0xID name`: a running routine, on the body or a scheduler task, until it ends.
- `clip 0xID name`: a clip that plays once, until it ends. A looping clip, including an idle that restarted after a gesture, holds until its last completed loop ends at least max(one cycle, 120 ticks) into it. A clip that reports a loop counts as looping from then on: an event turn routine's idle step that 0x70 cut short carries on as a looping idle with no new start row ([#969](https://github.com/GordianXI/GordianXI/issues/969)).
- `effect 0xID name`: started during the event and younger than 120 ticks (2 s).
- `camera`, `moving 0xID`, `fade`.

Time for these rules is the clip's own clock and the game clock, in 60 Hz ticks. The hold (15 frames) and the timeout (900 frames, 30 s at 30 fps) count frames.

In `gated` mode the capture presses on the frame after the gate has been open `hold` frames in a row (at least 1). A gate still closed 900 frames after the prompt appeared presses anyway, with `"forced": true`. `hold N` presses N frames after the prompt appears (at least 1), and `manual` never presses. In both, the gate is still computed and stamped. A query with no answer left reports `waiting`, marks `pause`, and waits for `/capture choose N`; it is never forced. `choose N` sent while no query waits becomes the next answer. A press that doesn't take (the same prompt still waiting 60 frames after it) is repeated.

**The press** goes through the session's `InputState`, the path a key pressed in the viewport takes. The key is the input profile's first plain keyboard key for the action. Confirm on a line. On a query, the next answer is taken when the gate opens (when the prompt appears in `hold N` mode), and the cursor moves to its row during the hold, `MenuDown` / `MenuUp` one key per frame. The press confirms once the cursor is on that row, waiting for it when it isn't there yet. The key goes down before the frame's update and up after it, so it is held for exactly one update. The `press` row (`advance`, or `choice` with `value`) is the Confirm frame; cursor moves are not presses. It keeps the `gate` it was pressed under, even when the press closes the prompt in that same frame. A choice's `value` is the shown row, 1-based, not counting rows the script hides. Input is only sent while an event runs and its dialog is a prompt or a query. From taking a query's answer until the menu closes, the query is answered: nothing waits or pauses.

## The stamp

`CaptureStampOverlay` draws one line of white text on a black box, 8 px from the top-left corner, 14 px high on a 1080-line frame (scaled with the frame height). It goes on ImGui's foreground draw list, as the frame's last pass, over the game, its fades and the stock UI. In the capturing viewport nothing else is drawn in that pass: the performance and position overlays and the interactive ImGui windows are not shown. The text is `CaptureStamp.Format`:

```
F001391 E3504 c00584 | GATE | oro1>Gondebaud
```

`F` frame, `E` event id and `c` event clock (`E---- c----` outside an event), then, after one `| `, the flags separated by spaces in the order `GATE ADV CHOICE FORCED`, then up to three of the frame's starts as `name>entity name`, routines first, then clips no routine started (an idle restarting), with `+N` for the rest (a routine's clips, effects, starts past three). `GATE` shows on every frame the gate is open (the press frame included, from the gate it was pressed under), `ADV` on any press (a query's confirm included), `CHOICE` while a query waits and `FORCED` on a forced press. The stamp is drawn only while armed. Turning it off removes the `stamp` field and nothing else.

On the first run (event 3504, 1920x1080) the stamp stayed clear of the query window and the log, which sit at the bottom of the screen.

Text fields (`options`, `entity_name`) are UTF-8 as they are: GordianXI holds them decoded from the game's own encoding, and the files are written without escaping (`CaptureRecorderTextTests`).

## Recording

1. **Readback** (`CaptureReadback`). Only the staging copy and its fence run on the render thread. Before its frame, outside the GPU lock, the render thread reserves one of four staging textures. After the stamp it copies the back buffer into that texture and submits the copy with a fence, then presents. The capture's worker thread takes the presented frame, waits for its fence, maps the texture under the GPU lock (the lock every window draws under; D3D11 maps through the device's one context), copies its rows into a pooled buffer and gives the texture back. The render thread only waits when all four textures are still with the worker.
2. **Pre-roll** (`CaptureRecorder`, on the worker thread). While armed, frames go into a pool of buffers allocated once at arming: `ceil(pre * 30) + 1` frames of pre-roll plus 17 (15 for the encoder to fall behind by, 2 in the worker's hands), at the back buffer's size. At 1080p and 2 s that is 78 buffers, 616 MB. With no free buffer the worker waits up to 2 s, then records a black frame in its place, so video frame i stays timeline row i, and lists it in `run.json` under `known_bad_frames`. A changed `pre` resizes the pool once no run is recording; a changed back buffer size ends the run first.
3. **Runs** (`CaptureRunTracker`). An event's tick 0 starts a run, which keeps the pre-roll frames presented within `pre` seconds before it. After an event ends, another event starting within `grace` seconds joins the run. Otherwise the run ends `post` seconds after the last end. That is only known once the grace window has passed, so the run records on until then and is cut back at the end. Disarming, a back buffer resize or closing the viewport ends a run early, keeping what it has.
4. **Encoder.** A raw pipe into ffmpeg has no per-frame time, so the frames go in a Matroska stream written in-process (`MatroskaStreamWriter`, RFC 9559). It has a `V_UNCOMPRESSED` track whose FourCC is `BGRA` or `RGBA` per the swapchain, and an `A_PCM/INT/LIT` 48 kHz stereo track. Every block carries a µs timestamp in a cluster of its own. A writer thread feeds `ffmpeg -filter_threads 2 -f matroska -i pipe:0 -fps_mode passthrough`, at below-normal priority, with audio to FLAC and one of two videos:
   - **Near-lossless**, the spec's default: `-vf scale=out_color_matrix=bt709:out_range=full -c:v libx264 -preset ultrafast -qp 6 -g 1 -pix_fmt yuv444p -threads 3`, tagged BT.709 full range so players and ffmpeg's own conversion back to RGB use the same matrix. A 1080p frame comes back within about 47 dB PSNR of the lossless one, with default decode options too. The `ultrafast` preset encodes 1080p at 30 fps on about one core, where `veryfast` and FFV1 each take about 2.8 and compete with the game for the CPU. It is 14% bigger than `veryfast` (38 against 34 MB/s on the same 10 s). Three threads still encode 3.4 times faster than the frames come, so a run's pre-roll clears quickly without the encoder taking every core.
   - **Lossless** (`--capture-lossless`, `/capture lossless on`): `-c:v ffv1 -level 3 -g 1 -slices 16 -slicecrc 1 -pix_fmt bgr0 -threads 6`. Six threads keep it 1.5 times faster than the frames come.

   At the end, `ffmpeg -nostdin -c copy -frames:v N -t T` cuts the video to the kept frames (`-nostdin`: the cut must not read the console it inherits, as under `dotnet run`). Every frame is a keyframe, so the cut is exact. ffmpeg's Matroska output stores timestamps in milliseconds; `present_us` in the timeline keeps microseconds.
5. **Audio** (`CaptureAudioRing`). `AudioEngine.CaptureTap` gets every chunk the mixer hands the device, with its index and the time it was mixed. A sample's time comes from the median offset of the last 256 chunks. A sound lands at the frame whose update started it, within one 512-frame chunk (about 11 ms). The output device's queue (about 43 ms, `AudioEngine.TargetLatencyFrames`) is not included; `run.json` says so and gives `audio_drift_samples` over the run. Without an audio device, `run.json` says `"audio": "none"`.

While a run records, its rows go to `timeline.part.jsonl` in the run directory, flushed after every row, so a tool following the file sees a waiting choice or an event's end on the frame it happens. A run directory, `<YYYYMMDD>_<HHMMSS>_<first event id>`, holds `video.mkv` (video and audio), `timeline.jsonl` and `run.json`. `run.json` has the implementation and spec version, size, frame count, `first_frame` and `last_frame`, the events with their begin and end frames, the settings, the audio source, `known_bad_frames`, `late_frames` (frames whose update stepped more than 2) and any encoder error.

At 1080p the near-lossless video comes to 32-37 MB per second and FFV1 to about 52 (event 3504, answer 1: 1.5 GB and 2.1 GB for the run's 39.5 s). `run.json` names the video under `settings.video`.

## Verification

First runs, 2026-12-08, LSB, Southern San d'Oria (230), event 3504 (Gondebaud), set up with `!completequest 1 92` and talked to at `!pos 123.754 0 92.125`, at 1920x1080 under gamescope.

- **Answer 1** (before the measured clock steps: the real interval with the remainder carried). 1,185 frames, video and rows matching, 3 late frames (steps of 3 and 4), 13 presses including the choice. The query opened at clock 584, two updates after `oro1` started (580). The gate held for `oro1` until it finished (clock 674), then for the idle that came back after it until its first 128-tick cycle ended. It opened at clock 802 and pressed 15 frames later.
- **Answer 2, recording against disarmed.** The same event presented 549 frames both times. Present intervals over the event:

| | mean | median | p95 | max | over 40 ms |
|---|---|---|---|---|---|
| recording, run 1 | 33.32 ms | 33.35 ms | 37.32 ms | 64.11 ms | 10 |
| recording, run 2 | 33.34 ms | 33.30 ms | 41.35 ms | 70.83 ms | 40 |
| disarmed (no readback) | 33.33 ms | 33.31 ms | 35.28 ms | 38.25 ms | 0 |

Those runs read frames back on the render thread and encoded FFV1.

- **The readback moved off the render thread, near-lossless video** (2026-12-08, answer 1, the 21 s event, 1186-1187 frames a run). The host was busy throughout (load average 14 on 16 cores, another client running). Run back to back, recording and disarmed match:

| answer 1 | interval p95 | over 40 ms | frame work p95 | late frames |
|---|---|---|---|---|
| before: render-thread readback, FFV1, recording | 37.09-37.14 ms | 11-13 | 10.3-12.2 ms | 0 (3 in the first run, 20261208_195312) |
| before: disarmed | 36.07 ms | 4 | 10.2 ms | 0 |
| after: worker readback, H.264, recording (2 runs) | 36.60, 36.61 ms | 7, 10 | 11.4, 11.8 ms | 0, 0 |
| after: disarmed, between them (2 runs) | 36.07, 36.59 ms | 2, 4 | 9.4, 10.4 ms | 0, 0 |
| after: lossless FFV1, recording | 37.17 ms | 12 | 13.5 ms | 0 |

With the readback on the render thread, it spent 1 ms a frame on average reading back (up to 10.6 ms). With the worker, it spends 0.02 ms copying; the worker's map and row copy take 1-1.4 ms on average. The rest of the cost is the encoder's CPU use: about one core for `ultrafast` against 2.8 for FFV1. One late frame came in a run made right after a fresh build (frame 975 of 20261208_203922, mid-event, while another client loaded the host). The frame slots and game steps don't depend on when `Present` returns, so present-time jitter never shifts the timeline.

**Windows (D3D11)**, measured by the maintainer against the local LSB (event 3504 recorded end to end; event 3500, 2,542 frames, video and rows matching, no bad or late frames): present interval p95 33.6 ms, frame work 4.4 ms. The worker's map and row copy average 9.4 ms at 1920x1009, against 1-1.4 ms on Linux. On D3D11 the fence reports signalled once the copy is submitted, so `Map` waits for the copy itself, under the GPU lock. That is fine at 1080p; at 4K it would take longer than a whole slot and hold the other windows' draws meanwhile.

Capture mode logs under its own category, `CAPTURE`. The `Capture: event N (recording|disarmed), ms: ...` log line gives these numbers for every event, armed or not, and `Capture: event N readback worker, ms: ...` the worker's.

- **Against the event VM run offline** (60 updates a second, against the retail DATs). Each routine starts on the frame the script asked for it. Each one-shot routine's last clip ends `length` ticks after its start on the event clock, and the routine on the next update (#966). Before #966 they ended at `length - 2`: `oro1` 96, 580 to 674; `tlb1` 80, 1392 to 1470; `pas0` 206, 1476 to 1680; `dis0` 93, 1878 to 1970.
- **Routines and clips** (run 20261208_205857_3504). `oro1` and its clip `or20` start on the same frame (clock 692), and both end 47 frames later (clock 786), when the idle restarts. The DAT (file 32412) gives `or20` 25 frames at 15 fps, 96 ticks, and `oro1`'s one step plays it for 96 ticks with a 10-tick blend-in. Retail's first timeline showed `or20` 10 ticks shorter (86) only because retail's recorder at that time started a clip after its blend-in; the spec has both recorders start a clip when its blend begins. `tlk0` plays `ta00` (53 ticks) then loops `tlk0` (187); its routine ends after its 239-tick pass, as the loop rule settles the clip. The offline run updates the VM 60 times a second and capture mode 30. A script step that takes one update (opcode 0x66 starting `oro1`, then a return, then 0x24 opening the query) lasts 1 tick offline and 2 here. So the query opens 2 ticks after `oro1` offline and 4 in the capture, and `tlk0` starts at tick 18 offline and 20 in the capture. Compare by update count, not raw ticks.

The gate cases of the spec are unit tests (`CaptureGateTests`), as are the stamp text (`CaptureStampTests`), the clock (`GameFrameClockTests`), the run window (`CaptureRunTrackerTests`), the motion trace (`MotionTraceTests`), a scripted event's rows with the press going through the locomotion update's input (`CaptureTimelineTests`), the launch arguments, and the Matroska stream read back by ffprobe (skipped without one).

## Known limits and possible differences from retail

- **Gesture timing differences from retail are GordianXI's, not the capture's.** The timeline shows GordianXI's real body; the first comparison with retail filed these as issues:
  - The idle stance after a gesture (#967).
  - Fixed since: a routine played two ticks on the frame it started and ended two ticks early (#966), a gesture replacing another snapped (#968), and gestures after a line started early (#970). An event gesture now shows tick 0 on its start frame: a 40-tick routine started on frame 0 ends its clip on frame 20 and is reported ended on frame 21, the frame after its last clip ends, as retail reports it (`MotionTraceTests`). A later step's looping clip of an event gesture could complete its loops a frame after retail's (#983): `or10` in `oro0` now loops at `oro0` ticks 182 and 294 on both clients.
- **An off-screen actor's event gesture starts late.** The renderer advances only the entities it draws. A gesture given to one off screen waits in its queue, holding the gate as `routine pending`, and starts with catch-up once drawn. The timeline shows that late start.
- **The stance resumes as a new clip.** When a one-shot gesture ends, the stance clip starts again, and the gate holds it like any new looping clip, at least 2 s. On event 3504 that adds 2.1 s after `oro1` before the query is answered. The spec says so, as the maintainer decided.
- **Effects never end** in the timeline. They hold the gate for their first 2 s.
- **Number input** (opcode 0xD4's number entry in the chat line) is never answered by the capture.
- **The capturing viewport** is the first main viewport whose render loop runs. It follows that viewport's character.
