// src/Gordian.Engine/Events/EventMessageNames.cs
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Engine.Ui;

namespace Gordian.Engine.Events
{
    /// <summary>
    /// Resolves the names a dialog line's 0x01 tags ask for (<see cref="IEventMessageContext.ResolveName"/>) from the
    /// game's own tables: items (the item DATs' name, log name and plural log name), key items (name and plural), zone
    /// names (d_msg ROM/165/84), weather nouns and adjectives (d_msg ROM/165/79), status names and adjectives (d_msg
    /// ROM/180/102, the basic-message table's 0x01 kinds 0x13 / 0x14), Records of Eminence objective names (ROM/307/16), Unity leader names (d_msg ROM/165/61 rows 419-429) and Trust lines (d_msg ROM/311/74, kind 0x88). The kinds come from <see cref="EventMessageFormatter"/>, which maps the other tag kinds
    /// onto these.
    /// </summary>
    public static class EventMessageNames
    {
        /// <summary>The "No Unity" row of <see cref="DMsgCategory.MiscStrings"/>; Unity leader n (1-11) is the row n after it.</summary>
        public const int UnityLeaderRow = 418;

        /// <summary>The Unity leaders (Pieuje ... Sylvie).</summary>
        public const int UnityLeaderCount = 11;

        public static string? Resolve(ResourceManager resources, byte kind, int id)
        {
            if (id < 0) return null;
            switch (kind)
            {
                // 0x23 prints the log name too, as retail does: "Obtained: Scroll of Instant Warp." (with 7F 80 01's capital), the
                // Sparks exchange's rows "Scroll of Instant Warp. (10)" (retail client on local LSB, 2026-12-10, #1033).
                case EventMessageFormatter.ItemKind:
                case EventMessageFormatter.ItemLogNameKind:
                    return resources.TryGetItem((uint)id, out var logItem) && logItem != null ? StockUiShop.LongName(logItem) : null;
                case EventMessageFormatter.ItemPluralKind:
                    return resources.TryGetItem((uint)id, out var pluralItem) && pluralItem != null ? StockUiShop.PluralName(pluralItem) : null;
                case EventMessageFormatter.KeyItemKind:
                    return resources.TryGetKeyItemName((uint)id, out var keyItem) ? keyItem : null;
                case EventMessageFormatter.KeyItemPluralKind:
                    return resources.TryGetKeyItemPlural((uint)id, out var keyItems) ? keyItems : null;
                case EventMessageFormatter.ZoneKind:
                    return resources.TryGetString(DMsgCategory.ZoneNames, id, out var zone) ? zone : null;
                case EventMessageFormatter.WeatherKind:
                    return resources.TryGetWeatherName(id, adjective: false, out var weather) ? weather : null;
                case EventMessageFormatter.WeatherAdjectiveKind:
                    return resources.TryGetWeatherName(id, adjective: true, out var weatherAdjective) ? weatherAdjective : null;
                case EventMessageFormatter.StatusKind:
                case EventMessageFormatter.StatusAdjectiveKind:
                {
                    // d_msg ROM/180/102: name, then adjective (falls back to the name when empty).
                    var table = resources.GetDMsgTable(DMsgCategory.StatusNames);
                    if (table == null || id >= table.Count) return null;
                    var subs = table.Records[id].SubStrings;
                    int sub = kind == EventMessageFormatter.StatusAdjectiveKind && subs.Count > 1 && !string.IsNullOrEmpty(subs[1]) ? 1 : 0;
                    return subs.Count > sub && !string.IsNullOrEmpty(subs[sub]) ? subs[sub] : null;
                }
                case EventMessageFormatter.MeritKind:
                    return resources.TryGetString(DMsgCategory.MeritStrings, id * 2, out var merit) ? merit : null;
                case EventMessageFormatter.JobPointKind:
                    return resources.TryGetString(DMsgCategory.JobPointStrings, id * 2, out var jobPoint) ? jobPoint : null;
                case EventMessageFormatter.RoeObjectiveKind:
                    return resources.RecordsOfEminence?.Objective(id)?.Name;
                case EventMessageFormatter.UnityLeaderKind:
                    return id is > 0 and <= UnityLeaderCount
                        && resources.TryGetString(DMsgCategory.MiscStrings, UnityLeaderRow + id, out var leader) ? leader : null;
                case EventMessageFormatter.TrustMessageKind:
                    return resources.TryGetString(DMsgCategory.TrustMessages, id, out var trustLine) ? trustLine : null;
                default:
                    return null;
            }
        }
    }
}
