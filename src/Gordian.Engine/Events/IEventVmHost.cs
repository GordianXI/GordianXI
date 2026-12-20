// src/Gordian.Engine/Events/IEventVmHost.cs
using System.Numerics;
using Gordian.Core.World;

namespace Gordian.Engine.Events
{
    /// <summary>Who says a message the VM prints.</summary>
    public enum EventSpeaker
    {
        /// <summary>No speaker: the text alone (opcode 0x48 / 0x49).</summary>
        None,
        /// <summary>The event's entity, or the entity the opcode names, with its name in front (0x1D, 0x2B, 0xB0).</summary>
        Entity,
    }

    /// <summary>
    /// What the event VM asks of the client: printing messages, showing a choice list, talking to the server and
    /// reading a few facts about the player and the entities. Everything here runs on the VM's tick thread.
    /// </summary>
    public interface IEventVmHost
    {
        /// <summary>
        /// Prints a zone dialog message. Returns how long (seconds) the message stays open, holding the following
        /// 0x23 wait; 0 for a message that does not wait. The player's confirm (<see cref="EventVm.Confirm"/>)
        /// closes it early.
        /// </summary>
        double PrintMessage(int messageId, EventSpeaker speaker, uint speakerServerId, ushort speakerIndex);

        /// <summary>
        /// Shows a query menu: the message's lines before its choice list as comments, its choices as options.
        /// <paramref name="hiddenMask"/> bit n set hides option n; <paramref name="defaultIndex"/> is the option the
        /// cursor starts on (counted over the shown options). The VM then polls <see cref="QueryResult"/>.
        /// </summary>
        void OpenQuery(int messageId, int defaultIndex, uint hiddenMask);

        /// <summary>
        /// 0 while the query is open, 255 when the player cancelled it, otherwise the 1-based number of the chosen
        /// option counted over every option of the message (hidden ones included, as retail numbers them).
        /// </summary>
        int QueryResult { get; }

        /// <summary>Closes the query menu (after the VM took its result).</summary>
        void CloseQuery();

        /// <summary>Sends the event update (0x05B mode 1) with the given parameter and marks a server reply pending.</summary>
        void SendEventUpdate(uint endParameter);

        /// <summary>
        /// Sends the event position update (0x05C mode 1: a warp within the zone, as a home point teleport) with the
        /// given parameter and destination (game units; heading in radians), and marks a server reply pending.
        /// </summary>
        void SendEventUpdateXzy(uint endParameter, float x, float y, float z, float heading);

        /// <summary>Whether an event update is still waiting for the server's reply (0x052 mode 1 clears it).</summary>
        bool ReceivePending { get; }

        /// <summary>Locks or releases the player's character control (opcode 0x20).</summary>
        void SetControlLock(bool locked);

        /// <summary>Whether an entity with this server id is in the zone (opcode 0x44).</summary>
        bool EntityExists(uint serverId);

        /// <summary>
        /// A fact about an entity the scripts read through the 0x7F00 / 0x7F80 operand keys: 0x06 job, 0x07 race,
        /// 0x08 level, 0x0A server id, 0x00-0x02 position (x, y, z in millimetres), 0x03 heading (0-4095).
        /// </summary>
        int GetEntityValue(uint serverId, int key);

        /// <summary>The Vana'diel game time value scripts store (opcode 0x83).</summary>
        int GameTime { get; }

        /// <summary>An opcode the VM stepped over without running, for diagnostics.</summary>
        void OnSkippedOpcode(byte opcode, int pc);

        /// <summary>
        /// The member at <paramref name="slot"/> of party <paramref name="party"/> (0 = the player's own party, where
        /// slot 0 is the player; 1 and 2 = the alliance's other parties), for the scripts' party actor codes
        /// (<see cref="EventVm.TryGetPartySlot"/>). False when the slot is empty.
        /// </summary>
        bool TryGetPartyMember(int party, int slot, out uint serverId, out ushort index)
        {
            serverId = 0;
            index = 0;
            return false;
        }

        /// <summary>
        /// Whether the party member <paramref name="serverId"/> has opened their Mog House to visitors (S2C 0x0DD / 0x0E2
        /// <c>MoghouseFlg</c>), for event opcode 0xC2 (#509).
        /// </summary>
        bool IsPartyMemberMogHouseOpen(uint serverId) => false;

        /// <summary>
        /// Where an entity stands (internal axes, Y = height), which way it faces (wire-convention radians) and its
        /// movement speed in yalms per second: an event entity's starting <c>EventPos</c> / <c>EventDir</c> /
        /// <c>MainSpeed</c> (XiEvent::XiEventInit), and the target of a look-at. False when the entity is unknown.
        /// </summary>
        bool TryGetEntityPose(uint serverId, out Vector3 position, out float heading, out float speed)
        {
            position = default;
            heading = 0;
            speed = 0;
            return false;
        }

        /// <summary>
        /// Places an entity for the event (the staging opcodes 0x36 / 0x37 / 0xBA, walks 0x1F / 0x5A, facing 0x39 /
        /// 0x1E / 0x4A / 0x4B): position, heading and, while walking, the walk speed (0 when standing).
        /// </summary>
        void SetEntityPose(uint serverId, Vector3 position, float heading, float speed)
        {
        }

        /// <summary>
        /// 0x33 (the event's own entity) / 0x59 sub 5 (a named actor): keeps the height the event places the entity at
        /// (true) or puts it on the floor (false); retail <c>Render.Flags0</c> bit 21 (XiEvents OpCodes/0x0033, 0x0059).
        /// </summary>
        void SetEntityKeepsHeight(uint serverId, bool keep)
        {
        }

        /// <summary>
        /// 0x92 (a named actor): hides the entity's name plate for the event (true) or shows it again; retail
        /// <c>Render.Flags3</c> bit 16 (XiEvents OpCodes/0x0092; the name plate reading is ours, #191).
        /// </summary>
        void SetEntityHidesName(uint serverId, bool hide)
        {
        }

        /// <summary>
        /// Sets (true) or clears one of an entity's other event render flags or its blink switch (opcodes 0x81, 0x94,
        /// 0xAB, 0xC0; XiEvents OpCodes/0x0081, 0x0094, 0x00AB, 0x00C0).
        /// </summary>
        void SetEntityRenderFlag(uint serverId, EventRenderFlags flag, bool set)
        {
        }

        /// <summary>The event render flags an entity has now; false when it is not in the zone.</summary>
        bool TryGetEntityRenderFlags(uint serverId, out EventRenderFlags flags)
        {
            flags = EventRenderFlags.None;
            return false;
        }

        /// <summary>
        /// Sets an entity's event status, which stands in for its server status while the event runs (opcodes 0x4C / 0x4D:
        /// 8 opens a door, 9 closes it; XiEvents OpCodes/0x004C, 0x004D).
        /// </summary>
        void SetEntityEventStatus(uint serverId, byte status)
        {
        }

        /// <summary>
        /// 0x7E: seats an entity on a mount for the event (<see cref="WorldEntity.EventMount"/>), or puts it back on the
        /// server's mount, or on foot, with null (XiEvents OpCodes/0x007E, #1034). A missing entity is passed over, as in retail.
        /// </summary>
        void SetEntityMount(uint serverId, MountAppearance? mount)
        {
        }

        /// <summary>
        /// 0xB6 (the event's own entity): changes the look it is drawn with while the event runs, its race, face and gear
        /// (<see cref="EventAppearanceChange"/>; XiEvents OpCodes/0x00B6, #704).
        /// </summary>
        void SetEntityAppearance(uint serverId, EventAppearanceChange change)
        {
        }

        /// <summary>
        /// 0xB6 sub 0x0F (the event's own entity): the size it is drawn at while the event runs, in hundredths (retail
        /// <c>ModelSize</c> = the work value * 0.01, XiEvents OpCodes/0x00B6).
        /// </summary>
        void SetEntityModelSize(uint serverId, int percent)
        {
        }

        /// <summary>Sets an entity's event hide flag (opcodes 0x22 / 0x4E / 0x90).</summary>
        void SetEntityHidden(uint serverId, bool hidden)
        {
        }

        /// <summary>
        /// Turns the event message mode on (opcode 0x67, with its two work values) or off (0x68): while on, the HUD is
        /// hidden and the event's lines show on the screen instead of the log.
        /// </summary>
        void SetEventMessageMode(bool on, int x, int y)
        {
        }

        /// <summary>
        /// Opcode 0x77: stops the game clock at <paramref name="hour"/> (minute 0) and / or sets the weather number;
        /// -1 leaves that one alone.
        /// </summary>
        void LockEnvironment(int hour, int weather)
        {
        }

        /// <summary>Opcode 0x75: whether the zone is still reading room data (every sub then waits). Default: never.</summary>
        bool IsReadingRoomData => false;

        /// <summary>Opcode 0x75 sub 0: opens an indoor room of the zone without telling the server (<see cref="Gordian.Core.World.SubMapState.IndoorRoom"/>).</summary>
        void OpenIndoorRoom(int room)
        {
        }

        /// <summary>
        /// Opcode 0x75 sub 2: tells the server the player is in sub-map <paramref name="subMapNumber"/> (C2S 0x0F2, state 2).
        /// False when it could not be queued, and the opcode tries again next frame. Default: done.
        /// </summary>
        bool SendSubMapChange(int subMapNumber) => true;

        /// <summary>
        /// Opcode 0xA6 sub 0: asks the server for the event's sub-map number (C2S 0x0EB) and marks the S2C 0x10E answer
        /// pending. False when it could not be queued, and the opcode tries again next frame. Default: done.
        /// </summary>
        bool RequestSubMapNumber() => true;

        /// <summary>Opcode 0xA6 sub 1: whether the S2C 0x10E answer is still pending. Default: no.</summary>
        bool SubMapNumberPending => false;

        /// <summary>Opcode 0xA6 sub 2: the player's sub-map number (S2C 0x10E, else S2C 0x00A's).</summary>
        int SubMapNumber => 0;

        /// <summary>
        /// Opcode 0x93 (XiEvents OpCodes/0x0093): opens the item window on <paramref name="itemId"/>, or closes it for 0 (the
        /// Sparks exchange's "Are you sure" line, #1033). Default: nothing.
        /// </summary>
        void ShowItemInfo(ushort itemId) { }

        /// <summary>
        /// Opcode 0xB4 sub 0x0A (XiEvents OpCodes/0x00B4): opens the event timer window counting down from
        /// <paramref name="frames"/> (60 a second), unless it is already open (#1035). Default: nothing.
        /// </summary>
        void OpenEventTimer(int frames) { }

        /// <summary>Opcode 0xB4 sub 0x0B: closes the event timer window. Default: nothing.</summary>
        void CloseEventTimer() { }

        /// <summary>Opcode 0xB4 sub 0x0C: the event timer's frames left, 0 when it is not open. Default: 0.</summary>
        int EventTimerFrames => 0;

        /// <summary>
        /// Opcode 0xB4 sub 0x06 with flag 0: answers the open query with the option under its cursor, as Confirm would (a timed
        /// question running out, #1035). Default: nothing.
        /// </summary>
        void PressQuery() { }

        /// <summary>
        /// Opcode 0x71 subs 0x10 / 0x12 (XiEvents OpCodes/0x0071, <c>CodeOPENPASSWIN</c>): opens the number input window for
        /// a number of up to <paramref name="maxDigits"/> digits (a treasure casket's two-digit combination). Default: none,
        /// so the input reads as cancelled.
        /// </summary>
        void OpenNumberInput(int maxDigits) { }

        /// <summary>Opcode 0x71 subs 0x11 / 0x13: whether the number input window is still open. Default: no.</summary>
        bool NumberInputPending => false;

        /// <summary>
        /// Opcode 0x71 subs 0x11 / 0x13: the number entered, or 0 when the window was cancelled (retail reads the empty
        /// input buffer as a number, giving 0).
        /// </summary>
        int NumberInputResult => 0;

        /// <summary>
        /// Opcode 0x71 sub 0x00 (XiEvents OpCodes/0x0071): opens the password window for up to <paramref name="maxLength"/>
        /// characters, and marks the server's answer as awaited (<see cref="PasswordAnswerPending"/>). Default: none, so the
        /// text reads as empty and no answer is awaited.
        /// </summary>
        void OpenPasswordInput(int maxLength) { }

        /// <summary>Opcode 0x71 sub 0x01: whether the password window is still open. Default: no.</summary>
        bool PasswordInputPending => false;

        /// <summary>Opcode 0x71 sub 0x01: sends what was typed (C2S 0x060), also when the window was cancelled. Default: nothing.</summary>
        void SendPassword() { }

        /// <summary>Opcode 0x71 sub 0x02: whether the server has yet to answer the text (S2C 0x052 mode 3). Default: no.</summary>
        bool PasswordAnswerPending => false;

        /// <summary>
        /// Opcode 0x8C subs 0 and 2-5: sends a guild NPC recipe request (C2S 0x058) with the mode and the six values the
        /// sub names; modes 1-4 mark the S2C 0x031 answer pending (retail's <c>RecRecipeFlag</c>; mode 5 does not). False
        /// when it could not be queued, and the opcode tries again next frame. Default: done, nothing pending.
        /// </summary>
        bool SendRecipeRequest(ushort mode, ushort skill, ushort level, ushort param0, ushort param1, ushort param2, ushort param3, ushort param4) => true;

        /// <summary>
        /// Opcode 0x8C sub 1: whether the S2C 0x031 answer is still pending. Once it has arrived, its values are in the
        /// work zone (<see cref="EventWorkZone.ApplyRecipe"/> / <see cref="EventWorkZone.ApplyRecipeList"/>). Default: no.
        /// </summary>
        bool RecipePending => false;

        /// <summary>Opcode 0x5C subs 0-7 / 0x80-0x87: sets music slot <paramref name="slot"/> (0-7) to a track (#167).</summary>
        void SetMusicSlot(int slot, int musicNum)
        {
        }

        /// <summary>Opcodes 0x5D and 0x5C subs 0xA0 / 0xA1: eases the music to <paramref name="volume"/> (0-127) over <paramref name="time"/>.</summary>
        void SetMusicVolume(int volume, int time)
        {
        }

        /// <summary>Opcodes 0x69 (set, time 0) / 0x6A (ease): the volume (0-1) of the sound categories in <paramref name="mask"/>.</summary>
        void SetSoundVolume(int mask, float volume, int time)
        {
        }

        /// <summary>Opcode 0x9A: whether the music has finished loading the slot's track (the opcode waits until then).</summary>
        bool IsMusicReady => true;

        /// <summary>Opcode 0x78: the clock runs again and the zone's weather returns.</summary>
        void UnlockEnvironment()
        {
        }

        /// <summary>
        /// Reads a DAT by file id through the resource manager (opcode 0x72: the weather forecast files 7033 / 7037). Null
        /// when it cannot be read; the caller treats the bytes as untrusted.
        /// </summary>
        byte[]? LoadDat(int fileId) => null;

        /// <summary>
        /// Opcode 0x45: plays routine <paramref name="routine"/> of the scene resource DAT <paramref name="fileId"/> as task
        /// <paramref name="taskId"/> on two actors (server ids; 0 = the local player): its camera shots and fades.
        /// Returns how many 60 Hz frames the task runs; 0 when the resource or routine is missing, so a wait on it ends at once.
        /// </summary>
        int StartSceneTask(int taskId, int fileId, string routine, uint casterServerId, uint targetServerId) => 0;

        /// <summary>
        /// Opcode 0x73: <paramref name="casterServerId"/> casts spell animation <paramref name="animation"/> (presentation
        /// file 2800 + n) on <paramref name="targetServerId"/>, as an S2C 0x03A magic scheduler of type 0 plays it (server
        /// ids; 0 = the local player). The event does not wait for it.
        /// </summary>
        void StartMagicTask(int animation, uint casterServerId, uint targetServerId)
        {
        }

        /// <summary>
        /// Opcode 0xAD sub 0: <paramref name="casterServerId"/> plays item use effect <paramref name="animation"/>
        /// (presentation file 4912 + n) on <paramref name="targetServerId"/>, as an S2C 0x03A magic scheduler of type 1 plays
        /// it (server ids; 0 = the local player). The event does not wait for it.
        /// </summary>
        void StartItemTask(int animation, uint casterServerId, uint targetServerId)
        {
        }

        /// <summary>Opcode 0x52 (or the same task started again): stops the task's routine where it is.</summary>
        void StopSceneTask(int taskId)
        {
        }

        /// <summary>
        /// Opcodes 0x2D (CodeMAPSCHEDULOR) and 0x60 sub 2: plays the zone DAT's own routine <paramref name="routine"/> (as
        /// an S2C 0x039 map scheduler does) on two actors (server ids; 0 = the local player, or none for 0x60 sub 2).
        /// Returns how many 60 Hz frames the routine runs, so 0x54 can wait for it; 0 when the zone has no such routine
        /// or its length is not known, and a wait on it then ends at once.
        /// </summary>
        int StartZoneScheduler(string routine, uint casterServerId, uint targetServerId) => 0;

        /// <summary>Opcode 0x51 (CodeENDMAPSCHEDULOR): ends the zone routine <paramref name="routine"/> on the two actors.</summary>
        void StopZoneScheduler(string routine, uint casterServerId, uint targetServerId)
        {
        }

        /// <summary>
        /// Opcodes 0x34 / 0x35: the event deletes its actors and opens another zone for the scene (a zone id), or the
        /// player's own zone again.
        /// </summary>
        void OpenEventZone(int zoneId)
        {
        }

        /// <summary>
        /// As <see cref="OpenEventZone(int)"/>, telling 0x34 (<paramref name="removesActors"/>: the scene's actors are
        /// deleted and made again, the session's own zone included) from 0x35 (the scene goes back). Default: the plain call.
        /// </summary>
        void OpenEventZone(int zoneId, bool removesActors) => OpenEventZone(zoneId);

        /// <summary>Whether the zone of <see cref="OpenEventZone"/> is still loading (0x34 / 0x35 wait for it).</summary>
        bool IsEventZoneLoading => false;

        /// <summary>
        /// Opcodes 0x89 / 0xC8: opens the event map on a zone's map (<paramref name="mapId"/> is a zone id; <paramref name="mapNumber"/>
        /// one of its maps, -1 for its first). #168.
        /// </summary>
        void OpenEventMap(int mapId, int mapNumber)
        {
        }

        /// <summary>
        /// Opcode 0x8B (CodeSETEVENTMARK): marker <paramref name="index"/> of map <paramref name="mapId"/> at world
        /// (<paramref name="x"/>, <paramref name="z"/>), labelled <paramref name="name"/>; shown on the event map when it is open.
        /// </summary>
        void SetEventMapMarker(int mapId, int index, float x, float z, string name)
        {
        }

        /// <summary>Opcode 0x8A: closes the event map.</summary>
        void CloseEventMap()
        {
        }

        /// <summary>
        /// Opcode 0xD4 sub-case 0: the query about to open has the zone's map behind it, showing the place of the option
        /// under the cursor (<see cref="SetQueryMapEntry"/>); it closes with the query.
        /// </summary>
        void OpenQueryMap()
        {
        }

        /// <summary>Opcode 0xD4 sub-cases 1 / 3 / 4 / 5: the map data of query option <paramref name="option"/> (1-based).</summary>
        void SetQueryMapEntry(int option, EventQueryMapEntry entry)
        {
        }

        /// <summary>
        /// Opcodes 0x1E / 0x4A / 0x79 (lookatone): an entity (server id; 0 = the local player) looks at another or at itself,
        /// with retail's speech frame (the target's skeleton reference to aim at, #555); <paramref name="targetServerId"/>
        /// <see cref="uint.MaxValue"/> ends the look (0x7B).
        /// </summary>
        void SetEntityLook(uint serverId, uint targetServerId, int speechFrame)
        {
        }

        /// <summary>
        /// Opcode 0x79 sub 2: an entity (server id; 0 = the local player) holds its head on a fixed look axis, the two work
        /// values retail stores as <c>LookAxisX</c> / <c>LookAxisY</c> with look mode 2; 0x7B or another look ends it.
        /// </summary>
        void SetEntityLookAxis(uint serverId, int axisX, int axisY)
        {
        }

        /// <summary>
        /// Opcode 0x59 sub 2 / 3: the speed an entity (server id; 0 = the local player) turns its head at (retail
        /// <c>TurnSpeedHead</c>, a work value).
        /// </summary>
        void SetEntityHeadTurnSpeed(uint serverId, int speed)
        {
        }

        /// <summary>
        /// Opcode 0x59 sub 0 / 1: the speed an entity (server id; 0 = the local player) turns its body at (retail
        /// <c>TurnSpeed</c>, a work value; read as 4096ths of a turn per 60 Hz frame, provisional).
        /// </summary>
        void SetEntityTurnSpeed(uint serverId, int speed)
        {
        }

        /// <summary>
        /// Opcode 0x6C: the entity's current colour alpha (0x80 = opaque). False when the entity has no model to fade, and
        /// the opcode then goes on at once.
        /// </summary>
        bool TryGetEntityAlpha(uint serverId, out int alpha)
        {
            alpha = WorldEntity.OpaqueEventAlpha;
            return false;
        }

        /// <summary>Opcode 0x6C: sets the entity's colour alpha (0 = invisible, 0x80 = opaque).</summary>
        void SetEntityAlpha(uint serverId, int alpha)
        {
        }

        /// <summary>Opcode 0x46: the event takes the camera from the player (true) or gives it back.</summary>
        void SetEventCamera(bool held)
        {
        }

        /// <summary>
        /// Opcodes 0x2C / 0x5B / 0x66: an entity (server id; 0 = the local player) plays the motion routine
        /// <paramref name="routine"/> toward <paramref name="targetServerId"/>, from its own motions
        /// (<see cref="EventMotionSource.Own"/>), after loading the event motion DAT <paramref name="resource"/>
        /// (<see cref="EventMotionSource.Bank"/>: a file id), or from a player-model motion package
        /// (<see cref="EventMotionSource.Package"/>). Returns how many 60 Hz frames it plays (0 when it has none).
        /// </summary>
        int PlayEntityMotion(uint serverId, EventMotionSource source, int resource, string routine, uint targetServerId) => 0;

        /// <summary>
        /// Opcodes 0x5B / 0x66, before the motion starts: reads the event motion DAT or motion package
        /// <paramref name="resource"/> onto the entity (server id; 0 = the local player). True when the entity did not have
        /// it yet in this event (the opcode then waits for the read, <c>EventVm.MotionResourceReadTicks</c>).
        /// </summary>
        bool LoadEntityMotion(uint serverId, EventMotionSource source, int resource) => false;

        /// <summary>
        /// Opcode 0x6E: an entity (server id; 0 = the local player) plays an emote (the C2S 0x05D ids: 13 = clap), with
        /// the opcode's second byte as <paramref name="variant"/>. Returns how many 60 Hz frames it plays (0 when it has none).
        /// </summary>
        int PlayEntityEmote(uint serverId, int emote, int variant) => 0;

        /// <summary>
        /// Event string <paramref name="index"/> (0-3) the server sent with the event (S2C 0x033) or since (S2C 0x05D), or
        /// null: opcode 0xB4 sub 0x01 copies it into a work string (#1042).
        /// </summary>
        string? GetEventString(int index) => null;

        /// <summary>Opcode 0x50: the entity stops the event motion <paramref name="routine"/>.</summary>
        void StopEntityMotion(uint serverId, string routine)
        {
        }
    }

    /// <summary>Where an event motion comes from (<see cref="IEventVmHost.PlayEntityMotion"/>).</summary>
    public enum EventMotionSource : byte
    {
        /// <summary>The entity's own loaded motions (0x2C).</summary>
        Own,

        /// <summary>An event motion DAT loaded onto the entity first (0x5B).</summary>
        Bank,

        /// <summary>A motion package of a player-model entity (0x66, XiEvents' ReadTpcEventMotionRes).</summary>
        Package,

        /// <summary>
        /// The entity's own turn routine (<c>@tl0</c> / <c>@tr0</c>) an event turn plays (#969): a body motion only, with
        /// none of a scheduler routine's effects.
        /// </summary>
        Turn,
    }
}
