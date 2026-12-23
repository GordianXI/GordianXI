# GordianXI Performance & Telemetry Reference Guide

This document establishes the runtime telemetry definitions, monitoring architecture, and performance thresholds (**Good**, **Warning**, **Bad**) for GordianXI.

---

> **In the viewport:** the performance overlay (hidden by default; Ctrl+F12 or `/perf fps | full`, #30) shows FPS, the frame pacing graph and 1% low, draw calls, CPU and GPU pass timings (GPU on Direct3D 11 for now) and the managed heap, allocation rate and GC counts below, per viewport window. See [rendering/viewport-and-terrain.md](rendering/viewport-and-terrain.md#tier-3-imgui-overlays-and-the-performance-overlay-30).

## 📊 Telemetry Metrics & Operational Thresholds

| Metric Display | Category | Description & Units | 🟢 Good (Optimal) | 🟡 Warning (Investigate) | 🔴 Bad (Critical Issue) |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **`IN` (Rate / Bandwidth)** | Network | Packets the server is sending us per second (`c/s`) and throughput (`KB/s`). *Traffic, not speed* | Follows the scene: more characters and combat nearby means more | High **in a quiet spot** for more than a moment | **> 150 c/s** sustained with little around *(server loop or flood)* |
| **`OUT` (Rate / Bandwidth)** | Network | Packets we send per second (`c/s`) and throughput (`KB/s`). *Traffic, not speed* | **about 2.5 c/s** idle or running, **about 4** with PacketFlow; short bursts for actions and menus | **> 15 c/s** for more than a moment | **> 80 c/s** *(we are flooding the server)* |
| **`DROPS`** | Network | Sequence number gaps & duplicate UDP chunks dropped | **0** | **1 – 5** / min *(sporadic UDP packet loss)* | **> 10** / min *(severe packet loss / desync)* |
| **`LATENCY`** | Network / Dispatch | Microsecond duration to decode & dispatch packet opcode | **< 5 µs** | **10 – 50 µs** | **> 100 µs** *(stalling packet processing)* |
| **`HEAP`** | Memory | Total live managed heap size in Megabytes (`MB`) | **250 – 500 MB** with one zone loaded; over 1 GB is normal with several *([heap size](#heap-size))* | **> 500 MB** with one zone loaded, or not back down a few minutes after leaving zones | **Keeps growing** with nothing new loading *(potential leak)* |
| **`ALLOC RATE` (`+MB/s`)** | Memory | Heap allocation velocity in Megabytes per second | **< 3 MB/s** with one character in town *([targets](#allocation-targets))* | **3 – 10 MB/s** *(something allocates every frame)* | **> 10 MB/s** *(frequent collections, worse on slower machines)* |
| **`GC(0/1/2)`** | Memory | Cumulative collections across Gen 0, Gen 1, and Gen 2 | **Gen 0: < 1 / s**<br>Gen 1: < 0.1 / s<br>**Gen 2: 0** | **Gen 0: 2 – 5 / s**<br>Gen 1: 0.5 – 1 / s<br>**Gen 2: > 0** *(rare)* | **Frequent Gen 1 / Gen 2 collections** *(causes micro-stutters)* |
| **`PAUSE %`** | Memory | Ratio of wall-clock time spent in GC pause | **< 0.5%** | **1.0% – 3.0%** | **> 5.0%** *(noticeable frame hitches)* |
| **`GRID`** | 3D Simulation | 3D uniform spatial grid query duration (Radius, Nearest, Cone) | **< 5 µs avg**<br>`< 20 µs peak` | **20 – 50 µs avg**<br>`50 – 100 µs peak` | **> 100 µs avg** *(degenerate grid partitioning)* |
| **`RECKONING`** | 3D Simulation | Dead-reckoning position extrapolation cycle time | **< 20 µs** for 100 ents<br>`(> 5M ents/s)` | **50 – 100 µs** for 100 ents<br>`(1M - 2M ents/s)` | **> 250 µs** for 100 ents<br>`(< 400K ents/s; impacts 60 FPS budget)` |

---

## 🔍 Metric Deep-Dive & Diagnostic Meaning

### 1. Network Throughput & Packet Rates (`IN` / `OUT`)
* **These are traffic readings, not a score.** They show how much the server and the client are saying, not how much GordianXI could process, so a higher number is neither better nor worse in itself. What matters is whether it fits the scene. How fast packets are handled is `LATENCY` (section 3), and packets lost are `DROPS`.
* **What it measures:** Inbound and outbound datagram packet chunks (`0x0A` framed structures), per character and total throughput in Kilobytes per second (`KB/s`), calculated over a rolling 250ms window alongside a 30-second moving average.
* **Interpretation:**
  * Sending, idle or running around: ~2.5 c/s at retail's 0.4 s send cycle, ~4 c/s at PacketFlow's 250 ms (one `0x015` per datagram, #991).
  * A high `OUT` is the one to act on: the server sees it, and it means something of ours is sending every frame or resending.
  * A high `IN` is normal in a crowd or a big fight. It is a problem only when the scene doesn't explain it, or when `LATENCY` or `DROPS` rise with it.
  * The limits (15, 80 and 150 c/s) are estimates from early development, not measured.

### 2. Sequence Discrepancies (`DROPS`)
* **What it measures:** Unacknowledged UDP sequence gaps and duplicate datagrams safely dropped by sequence sliding window deduplication.
* **Interpretation:**
  * A non-zero count indicates real network packet loss between client and server.
  * Occasional drops (1–5) are normal over commercial Wi-Fi/Internet connections.
  * Sustained increases indicate router packet drop, firewall throttling, or server socket buffer overflow.

### 3. Opcode Dispatch Latency (`LATENCY`)
* **What it measures:** High-resolution time (using CPU timestamp counter `Stopwatch.GetTimestamp()`) spent in `PacketDispatcher` locating the opcode handler in the $O(1)$ 512-slot array and executing the zero-allocation `readonly ref struct` decoder.
* **Interpretation:**
  * Normal dispatch takes **< 1 µs** to **3 µs**.
  * Latency above 50 µs indicates that an opcode handler is executing blocking I/O, disk access, or complex locks inside the network receiver thread.

### 4. Managed Heap & Allocation Velocity (`HEAP` and `+MB/s`)
* **What it measures:**
  * **HEAP:** Managed memory in use when the last collection of any kind ended (`ManagedHeap.SizeAtLastGc`: `GC.GetGCMemoryInfo` heap size less free space), so it steps at each collection and leaves out what was allocated since. Before #1378 it was `GC.GetTotalMemory(false)`, which reads too low, even below zero, while pinned objects keep mostly free gen0 regions: the runtime counts gen0 only up to the region being allocated from but subtracts the free space of all of them (measured on .NET 10.0.16 in a bare program: 3.4 MB for a real 10.3 MB).
  * **ALLOC RATE (`+MB/s`):** Bytes allocated by the managed runtime per second (`AllocationRate`, shared by the overlay and `MemoryHealthTracker`). It reads `GC.GetTotalAllocatedBytes(false)` and, under Server GC while that stands still, the precise `GC.GetTotalAllocatedBytes(true)` (#1383). Under Server GC with dynamic adaptation, .NET 10 sums that total over the heaps in use only, so it drops when the GC stops using a heap and jumps back when it uses it again (dotnet/runtime#122299, fixed by dotnet/runtime#131069 on main, not yet in a 10.0 release). The cheap reading never goes backwards, so it stood still instead, and the rate read 0: 40 s in the App tests on 10.0.16, and 13 s at a time, 120 of 179 half-second samples, in a bare program on 10.0.9 alternating 16-thread bursts with a one-thread trickle (`DOTNET_gcServer=1 DOTNET_GCDynamicAdaptationMode=1`). The precise reading pauses every thread (0.05 to 1.4 ms with 4 to 64 busy threads), so it is taken only when the cheap reading has not moved since the last sample (a stall, or nothing allocated in between), for the sample after it moves again, and for the first interval. With workstation GC there is one heap, nothing to stall, and it is never taken. A delta with no collection in its interval is exact (the heap count only changes in a collection); across a collection it is taken only when it is not negative and no more than the collections could have taken in (gen0 plus the large and pinned object heaps at the last one, per collection), otherwise the last rate stays for that sample. The same bare program read 0 in no sample. It can still show a one-sample spike when a burst follows many small collections: the old reading spiked there too (up to 50 GB/s as it caught up). With a runtime that has the fix the cheap reading no longer stalls, and the precise one is taken only when nothing was allocated between two samples.
* **Interpretation:**
  * One character in a town allocates about 2-3 MB/s (measurements below). The packet path and the posing, UI and door paths under test allocate nothing per frame.
  * A higher steady rate means something allocates every frame or tick: a list or closure rebuilt per frame, string formatting, boxed enumerators.

#### Allocation targets
Set 2026-12-23 in place of "below 0.5 MB/s", which dated from basic 3D rendering and no longer matched the client. PROVISIONAL until the Beta audit ([#1406](https://github.com/GordianXI/GordianXI/issues/1406)) sets a budget per metric.

**The goal is no stutter from garbage collection, including on modest hardware** such as a laptop with integrated graphics. The rate is the early warning, not the goal: it decides how often gen0 is collected, while what is still in use decides how long each collection takes, and gen2 collections cost the most.

| Target | Value | Why |
|---|---|---|
| Steady rate, one character in town | under 3 MB/s | Measured 2.6 MB/s in Lower Jeuno (2026-12-01, #724), and 1.8 in Whitegate and 1.7 in Western Adoulin (2026-12-23, #1605's glows off) |
| One feature's share | under about 1 MB/s, compared on and off in the same spot | #1605's lamp glows took Western Adoulin from 1.7 to 13 MB/s; the total alone doesn't say which feature did it |
| Growth with frame rate | work that needn't run every frame has a rate cap | The same glows cost 3 MB/s at 60 fps and 12-16 at 240 (offscreen); with pooled lists and 60 casts a second, about 1 at each |
| Arrays of 85,000 bytes or more | none per frame or tick | They go on the large object heap, which only gen2 collections clean up. A list of about 10,600 references is that big |
| Gen2 collections in steady play | 0 | See [section 5](#5-garbage-collection-pressures-gc012-and-pause-) |
| `PAUSE %` | under 0.5% | As in the table above |

- **Spend memory where it saves work, not where code can avoid it.** Caches and one-time loads are fine. Something rebuilt and thrown away every frame should be kept, pooled (`ArrayPool`) or run less often. Small short-lived objects handed between threads are fine when reusing them would need locking.
- **Retail's allocation rate is not a target.** It is a native program without a garbage collector, so its allocations cause no such pauses. Compare memory, CPU, 1% lows and zoning time per character instead: [#394](https://github.com/GordianXI/GordianXI/issues/394) has the Windower baseline (820-850 MB private and about 0.6-1.2 cores a client at 60 fps).
- **Not measured:** any low-end machine. Every figure here is from an i5-12600K with an RTX 3070 Ti, and a slower CPU takes longer over each collection.

#### Heap size
Set 2026-12-23 in place of 25-150 MB good and over 1 GB bad, which dated from basic 3D rendering. PROVISIONAL like the allocation targets.

- **One zone loaded:** 250-500 MB is typical (the maintainer's figure; one character in Lower Jeuno read about 260-430 MB on 2026-12-01, #724, with the old `HEAP` reading).
- **Several zones loaded** (characters apart, or just after zoning): over 1 GB is normal. Zones no character uses are dropped after 60 s idle, checked every 30 s ([the purge](rendering/viewport-and-terrain.md)), and the figure steps down only at a later collection, so allow a few minutes.
- **Growth is the leak sign, not size.** Compare readings in the same place with the same zones loaded. The idle leak in [#572](https://github.com/GordianXI/GordianXI/issues/572) went from about 1,000 to 4,200 MB in 10 hours in one spot.
- **Size still matters on modest hardware.** A machine with 8 GB of RAM and integrated graphics shares that memory with the GPU, so data nothing uses should be released. Not measured on one yet.

#### Allocation sources in town (#724)
In town with players around the client allocated a steady **~32 MB/s** (published release) and **~20 MB/s** (Debug), measured with `dotnet-counters` and a 30 s `dotnet-trace --profile gc-verbose` on 2026-11-30 (gen0 about 4 a second, 0.8 ms median pause). The rate scales with characters on screen times frames per second. #724 removed the sources that trace named:

| Share before | Source | Fix |
|---|---|---|
| 57 % (17.5 MB/s) | `SkeletonPoseEvaluator.EvaluatePose`: two `Vector3[]`, a `Quaternion[]` and a `bool[]` per animated character per frame | Each character's joint palette keeps its pose arrays (`AnimationPoseBuffers`, [world/entities-and-animation.md](world/entities-and-animation.md#skeletal-animation-phase-5d)); the per-joint flags come from `stackalloc`. Measured: 3,832 bytes per Hume male (94 joints), 4,360 per Galka (107 joints) per frame, now 0. 30 characters at 144 fps were about 16.5 MB/s. |
| 15 % (4.6 MB/s) | Boxed enumerators from `foreach` over `IReadOnlyList<UiSpritePart>` (`UiFont.GetAdvance` per character of every name plate, `StockUiRenderer.DrawImage` / `DrawText`, the windows) | `UiImage.Parts` is an array; `UiFont` measures each glyph's advance once; the menu frame and button shape loops index. |
| 12-15 % (~4 MB/s) | `UiResourceLibrary.TrimResourceName` (`Substring` / `Trim`) for every UI part drawn | `UiSpritePart.TrimmedTextureName`, taken when the part is made. |
| ~1 % each | `GetOrAdd` factory delegates capturing `this` (`ResourceManager.GetActorEffects` / `GetGearEffects` / `GetSceneEffects`), `ZoneDoors.DoorEntities` and `WorldState.GetAllEntities` per frame and tick, the sub-environment keyframe lerp (`EnvironmentKeyframe`, `SkySlice` list, `ZoneEnvironmentSettings` per environment per frame), the `EntityAnimationState.AcceptIncoming` closure, name plate sort lists, the frame's entity array | Cached lookups before `GetOrAdd`; caller-owned lists and dictionaries (`GetAllEntities(List)`, `DoorEntities(world, into)`, `EvaluateClosed(..., into)`); keyframes and settings kept per sub-environment; a loop instead of the capturing lambda. |

Unit tests hold the zero-allocation paths with `GC.GetAllocatedBytesForCurrentThread` (`PoseBufferTests`, `UiFontAdvanceTests`, `ZoneDoorsScratchTests`). After (the maintainer's in-game test, 2026-12-01): **2.6 MB/s** in Lower Jeuno with players around, and about **5.0 MB/s** with five characters in three zones; animation, joint effects, stock UI, doors and interior lighting unchanged. The heap now climbs further between gen0 collections (about 260 to 430 MB with one character, 420 to 690 MB with five): Server GC's gen0 budget fills more slowly at the lower rate, so collections are farther apart while live memory stays level; that is expected, not a leak (read with the old `HEAP` figure; since #1378 it no longer climbs between collections). To measure: stand in the same spot (same zone, crowd and fps cap), read `+MB/s` on the overlay (`/perf full`) or `dotnet-counters monitor -p <pid> --counters System.Runtime` (`dotnet.gc.heap.total_allocated` rate), and `dotnet-trace collect -p <pid> --profile gc-verbose --duration 00:00:00:30` grouped by type and first `Gordian.*` frame for what remains. Debug builds also show `FfxiAdpcm.Filter0` / `Filter1` allocating `RuntimeFieldInfoStub` (~1.2 MB/s), which the release does not.

#### Character posing and joint palettes (#754)
A sampled trace of #735 round 2 put "joint palettes copied into the upload ring" at 7.4 % of the render thread (Konschtat valley view, Extended draw distance, 30 characters, [viewport-and-terrain.md](rendering/viewport-and-terrain.md)). Timing the code itself shows that figure was mostly **posing**, not the copy: the sampled stacks lose leaf frames (in the base the copy, `PushUniform`, shows 0 %, and after the change the same time shows up under an unrelated `Dictionary.set_Item`), so the whole of `UpdateJointPalette` was read as the copy. Measured with `Stopwatch` counters around the two halves of `EntityRenderer.UpdateJointPalette` in `BackendFrameTimeBenchmarkTests` (Release, RTX 3070 Ti, 1,500 frames a run, base and branch alternated, 2026-12-02; the counters were not committed):

| Part, ms per frame (30 characters) | Before | After |
|---|---|---|
| Pose: `EvaluatePose`, face, head look | 0.14-0.175 | 0.126-0.149 |
| Palette write into the upload ring | 0.023-0.032 | 0.010-0.014 |

The same on D3D11 and Vulkan, at the Default and Extended distances: the work is the same managed code on both. The render thread takes 2.2-4.0 ms a frame here, so posing is about 4-6 % of it and the palette write under 1 %. Together about 0.19 ms became 0.15 ms a frame; the frame's p50 CPU time (2.0-3.9 ms across the four cases) moved within run-to-run noise, as 0.04 ms is about 1-2 % of it.

What was done:
- **The palette is written straight into the ring** (`FrameUploadRing.ReserveUniform`): no 9,600-byte scratch block copied into the ring per character.
- **Only the joints the model's pieces read are written** (`GpuEntityModel.JointLimit`, the highest joint any vertex reads, worked out once at upload), not all 200 palette entries. The joints between the skeleton's end and that limit get the identity, as before; the rest of the slice keeps whatever an earlier frame left there, which no vertex of the model reads. The benchmark's characters (every race, starting gear) read 69-98 joints of their 93-108-joint skeletons. The shaders and the palette layout are unchanged.
- **Posing finds a clip's track for a joint through an array** (`AnimationClip.TrackFor`) instead of a dictionary lookup per joint, and checks whether an idle clip drives a weapon joint only when the weapons are re-parented into the hands. Posing is about 13 % cheaper; most of what is left is the per-joint sampling and hierarchy arithmetic itself.

Tried or weighed and left out:
- **Skip the upload when the pose has not changed.** Characters off screen are already skipped: the frustum cull (#752) comes before posing. On screen, every idle character plays a looping idle, so its pose changes every frame, and a pose that is unchanged cannot reuse last frame's slice: that slice belongs to a frame slot that is written again while this frame may still be in flight (the Vulkan race #695 fixed). Keeping the palette would need a buffer per character per frame in flight, to save a write that now costs about 0.4 µs. The benchmark draws with a zero time step, so its poses never change and a skip would look far better there than it would in game.
- **One ring write for every character's palette.** Writing straight into the ring already removed the extra copy. Binding one shared buffer at an offset per character would need dynamic uniform offsets, which means changing the resource layouts and the three skinning shaders, for a part that is now under 1 % of the frame.
- **Updating far characters' palettes less often.** Not done: there is no evidence retail does it (legacy parity first).

### 5. Garbage Collection Pressures (`GC(0/1/2)` and `PAUSE %`)
* **What it measures:** Cumulative collections in .NET 10 generational GC and the GC pause time percentage via `GC.GetGCMemoryInfo().PauseTimePercentage`.
* **Interpretation:**
  * Gen 0 collections are fast (< 1ms).
  * Gen 2 collections freeze all threads and can take 10–50ms. A growing Gen 2 count during normal gameplay is a warning of long-lived object leaks or large array allocations (LOH).

### 6. 3D Spatial Partition Grid (`GRID`)
* **What it measures:** Execution duration for 3D uniform spatial bin queries in `SpatialPartitionGrid`:
  * Spherical radius searches (`GetEntitiesInRadius`)
  * Nearest target queries (`GetNearestEntity`)
  * Directional FOV vision cone searches (`GetEntitiesInCone`)
* **Interpretation:**
  * Standard hash-grid cell lookup and distance check should complete in **1 – 4 µs**.
  * Sustained latency > 50 µs indicates degenerate clustering (e.g. hundreds of entities in a single 10-yalm cell) or excessive search radii.

### 7. Entity Dead-Reckoning Latency (`RECKONING`)
* **What it measures:** High-resolution duration to extrapolate positions, headings, and velocities across all active world entities between network position updates.
* **Interpretation:**
  * A 60 FPS frame has a total budget of **16.6 ms (16,666 µs)**.
  * Dead reckoning should consume less than **0.1%** of that frame budget (< 20 µs).
  * You can benchmark dead-reckoning cycle throughput at any time in the State Inspector using the **Benchmark** button.

---

## 🛠️ Performance Troubleshooting Runbook

| Symptom | Root Cause | Remediation |
| :--- | :--- | :--- |
| **`DROPS` increasing continuously** | Network packet loss or socket buffer overrun | Verify UDP network connection; ensure `EnableSequenceDeduplication = true` on `SessionNetworkManager`. |
| **`ALLOC RATE` > 10 MB/s** | Allocation in a per-frame or per-packet path | Compare with the suspected feature off, then profile with `dotnet-trace` or Visual Studio Diagnostic Tools; look for lists and closures rebuilt per frame, `new byte[]` in packet parsing, boxing, or LINQ queries. |
| **`LATENCY` > 50 µs** | Blocking operation on network thread | Ensure packet handlers do not perform synchronous file I/O or acquire contested locks. Hand off heavy tasks via Channels/Tasks. |
| **`GRID` > 100 µs** | Cell size mismatch or large search radius | Verify `cellSize` on `SpatialPartitionGrid` (default: 10.0 yalms); ensure radius search does not exceed 100 yalms. |
| **`PAUSE %` > 2%** | LOH allocations or frequent Gen 1/2 sweeps | Utilize `ArrayPool<byte>.Shared` and `Span<byte>` buffers instead of allocating arrays in datagram buffers. |
