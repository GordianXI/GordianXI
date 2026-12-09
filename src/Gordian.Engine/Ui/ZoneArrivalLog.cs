// src/Gordian.Engine/Ui/ZoneArrivalLog.cs
using System;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The zone-name line the client prints in the chat log on every zone-in (#579). Retail (local LSB capture 2026-11-15,
    /// <c>579-zone-arrival.png</c>): <c>=== Area: La Theine Plateau ===</c>, white like the other system text, printed with the
    /// zone-in itself (within 4 s of a <c>!zone</c>, while "Downloading data..." is still up and before any NPC spawns); a
    /// <c>!zone</c> into the zone the character is already in prints it again, and entering the Mog House prints <c>=== Area: Mog House 1F ===</c> (<c>579-mog-house-1f-area-line.png</c>). The server sends no such line (LandSandBoat has
    /// none), so it is the client's, from the zone name table (<c>ROM/165/84</c>). A Mog House room prints the menu messages'
    /// own line instead (<see cref="MogHouse1FMessage"/>, <see cref="MogHouse2FMessage"/>; #509): the zone id stays the city's
    /// there, so the zone name would name the city. Retail prints the Mog House line on a visit too (2026-12-08).
    /// <para>One per S2C 0x00A (<c>WorldState.ZoneEntered</c>), first login included. Each session has its own log, so a
    /// Ctrl+Tab session switch prints nothing. The zone name table is the app's: a zone-in before the app has attached it (the
    /// first login) is held and printed once it is.</para>
    /// </summary>
    public sealed class ZoneArrivalLog
    {
        private readonly object _lock = new();
        private readonly Action<string> _print;
        private int _pendingZone = -1;
        private int _pendingRoom;

        /// <summary>The menu messages (ROM/165/72) "=== Area: Mog House 1F ===" and "=== Area: Mog House 2F ===" (#509).</summary>
        public const int MogHouse1FMessage = 294, MogHouse2FMessage = 295;

        /// <param name="print">Adds a line to the session's chat log (system channel).</param>
        public ZoneArrivalLog(Action<string> print) => _print = print ?? throw new ArgumentNullException(nameof(print));

        /// <summary>The line for a zone name.</summary>
        public static string Format(string zoneName) => $"=== Area: {zoneName} ===";

        /// <summary>
        /// A zone-in: prints the line, or holds it until <paramref name="zoneName"/> can be read. <paramref name="mogHouseRoom"/>
        /// is the Mog House room the zone-in is to (S2C 0x00A <c>MyroomMapNumber</c>; 0 outside one), whose floor's line is the
        /// menu message read through <paramref name="menuMessage"/>.
        /// </summary>
        public void OnZoneEntered(ushort zoneId, Func<int, string?>? zoneName, int mogHouseRoom = 0, Func<int, string?>? menuMessage = null)
        {
            lock (_lock)
            {
                if (zoneName == null)
                {
                    _pendingZone = zoneId;
                    _pendingRoom = mogHouseRoom;
                    return;
                }
                _pendingZone = -1;
            }
            Print(zoneId, zoneName, mogHouseRoom, menuMessage);
        }

        /// <summary>The zone name table is now readable: prints a held zone-in, if any.</summary>
        public void OnZoneNamesAttached(Func<int, string?>? zoneName, Func<int, string?>? menuMessage = null)
        {
            if (zoneName == null) return;
            int zone, room;
            lock (_lock)
            {
                zone = _pendingZone;
                room = _pendingRoom;
                _pendingZone = -1;
            }
            if (zone >= 0) Print(zone, zoneName, room, menuMessage);
        }

        private void Print(int zoneId, Func<int, string?> zoneName, int mogHouseRoom, Func<int, string?>? menuMessage)
        {
            if (mogHouseRoom != 0)
            {
                bool upstairs = Gordian.Core.World.MogHouseRooms.IsSecondFloor(mogHouseRoom);
                string? line = menuMessage?.Invoke(upstairs ? MogHouse2FMessage : MogHouse1FMessage);
                _print(string.IsNullOrWhiteSpace(line) ? Format(upstairs ? "Mog House 2F" : "Mog House 1F") : line.Trim());
                return;
            }
            string? name = zoneName(zoneId);
            if (!string.IsNullOrWhiteSpace(name)) _print(Format(name.Trim()));
        }
    }
}
