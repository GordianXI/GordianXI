// src/Gordian.Engine/Sessions/CharacterSession.JobsAndDelivery.cs
using System;
using System.Collections.Generic;
using System.Threading;
using Gordian.Core.Network.Packets;
using Gordian.Engine.Ui;

namespace Gordian.Engine.Sessions
{
    public sealed partial class CharacterSession
    {
        private (JobId Main, JobId Sub) _shownJobs;
        private int _jobChangeAsked;

        /// <summary>
        /// The moogle's Change Jobs (#1284, C2S 0x100) and the Delivery Box (#1153, C2S 0x04D / S2C 0x04B). The jobs and their
        /// levels come with S2C 0x01B; LandSandBoat answers a change with it and the rest of the character's state, which the
        /// other windows already follow.
        /// </summary>
        private void AttachJobsAndDelivery()
        {
            var menus = ActionService.Menus;
            menus.Jobs = () => new StockUiJobs((int)LocalPlayer.MainJob, (int)LocalPlayer.SubJob, LocalPlayer.UnlockedJobs, LocalPlayer.JobLevels);
            menus.JobChangeRequested = (main, sub) =>
            {
                Interlocked.Exchange(ref _jobChangeAsked, 1);
                return ProgressionModule.SendMyRoomJobChangeAsync(main, sub);
            };
            LocalPlayer.StatsUpdated += OnJobsShown;

            menus.DeliveryBoxCommands = new DeliveryBoxCommands(SocialModule);
            menus.DeliveryLine = PostDeliveryLine;
            menus.Resting = () => LocalPlayer.ServerStatus == Gordian.Core.Animation.RestPosture.StatusHealing;
            World.ZoneChanged += _ =>
            {
                menus.OnDeliveryZoneChanged();
                Delivery.Clear();
            };
        }

        /// <summary>
        /// S2C 0x01B: an open job list shows the new jobs, and a change asked for at the moogle plays the job change effect on the
        /// character, for the main and the support job alike (retail on local LSB, 2026-12-15, #1284).
        /// </summary>
        private void OnJobsShown()
        {
            ActionService.Menus.OnJobsChanged();
            var jobs = (LocalPlayer.MainJob, LocalPlayer.SubJob);
            if (jobs == _shownJobs) return;
            _shownJobs = jobs;
            if (Interlocked.Exchange(ref _jobChangeAsked, 0) == 0) return;
            if (World.TryGetByServerId(LocalPlayer.ServerId, out var self) && self != null) LevelChangeEffects.PlayJobChange(self);
        }

        /// <summary>A delivery box line from the client's system table, in the colour its row opens with.</summary>
        private void PostDeliveryLine(int message, IReadOnlyList<int> numbers)
        {
            if (Messages.FormatTableMessageRich(message, numbers, new[] { string.Empty, string.Empty, StockUiDelivery.BoxWord }) is { Count: > 0 } lines)
            {
                var code = Messages.TableColourCode(message);
                foreach (var line in lines) Chat.Log.Add(StandardMessages.TableLine(code, line, DateTime.Now));
                return;
            }
            ushort item = (ushort)(message is StockUiDelivery.SaleOne or StockUiDelivery.SaleMany ? numbers[2] : numbers[1]);
            string name = StockUiShop.Lookup(id => ActionService.Menus.ItemLookup?.Invoke(id), item).Name;
            Chat.Log.Add(ChatLogChannel.Echo, StockUiDelivery.Fallback(message, numbers, name));
        }
    }
}
