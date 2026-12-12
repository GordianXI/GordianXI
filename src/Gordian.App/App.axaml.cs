using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Gordian.App.Services;
using Gordian.Core.Network;
using Gordian.Core.World.Collision;
using Gordian.Engine.Sessions;

namespace Gordian.App;

public partial class App : Application
{
    private ZoneCollisionService? _zoneCollision;
    private Gordian.App.Graphics.ZoneCachePurger? _zonePurger;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // The FFXI install switches without a restart only while nothing uses it (#665): no viewport window (the lobby
        // included) and no logged-in character. The shared graphics device lives exactly as long as a window holds it, and
        // the GPU caches live on it, so "no device" also means nothing from the old install is left on the GPU.
        AppResourceManager.UsageProbe = () => AppResourceManager.DescribeUsers(
            SessionRegistry.Default.ActiveSessions.Count,
            ViewportWindowManager.Default.HasOpenWindows,
            Gordian.App.Graphics.SharedGraphicsDevice.Current != null);
        AppResourceManager.InstallSwitched += Gordian.App.Audio.GameAudioService.UseResourcesIfCreated;

        // Every session, displayed or not, follows the collision of its own zone (loaded off the UI thread).
        _zoneCollision = new ZoneCollisionService(SessionRegistry.Default,
            zoneId => AppResourceManager.Instance?.TryLoadZoneCollision(zoneId));
        // Zones no logged-in character or window uses leave the caches after a minute (#576).
        _zonePurger = new Gordian.App.Graphics.ZoneCachePurger(SessionRegistry.Default);
        // Building interiors near the player are walked as well (#68).
        Gordian.Core.World.SubAreaTracker.InteriorCollisionLoader = subAreaId => AppResourceManager.Instance?.TryLoadSubAreaCollision(subAreaId);

        // Event dialog (NPC talk): the zone's scripts and dialog table, and the names its text refers to.
        Gordian.Engine.Events.EventDialogController.DatLoader = fileId => AppResourceManager.Instance?.LoadDatBytesByFileId(fileId);
        Gordian.Engine.Events.EventDialogController.DatPathLoader = path => AppResourceManager.Instance?.LoadDatBytes(path);
        // The shared ROM/0/0 routines an event's 0x2C names (kesu, deru), for their colour (#750).
        Gordian.Engine.Events.EventDialogController.SharedRoutines = () => AppResourceManager.Instance?.GetSharedRoutineEffects()?.Routines;
        // Weapon skill / ability / spell effects (#132): decoded on the network thread when the action arrives, so the
        // renderer finds them cached instead of parsing the DAT mid-frame.
        Gordian.Core.Animation.ActionMotionLibrary.EffectsPreloader = (fileId, directory) => AppResourceManager.Instance?.GetSceneEffects(fileId, directory);
        // Zone routines an event starts (0x2D, #226): their length from the loaded zone, for the event's 0x54 wait.
        Gordian.Engine.Events.EventDialogController.ZoneRoutineFrames = (zoneId, routine) =>
        {
            var zone = AppResourceManager.Instance?.TryGetLoadedZone(zoneId);
            if (zone == null) return 0;
            int frames = 0;
            foreach (var (_, found) in zone.MapRoutines.Find(routine)) frames = System.Math.Max(frames, found.TotalFrames);
            return frames;
        };
        // A door's open / clos an event starts and waits on (0x2D / 0x54, #233): the length of its leaves' move.
        Gordian.Engine.Events.EventDialogController.DoorRoutineFrames = (zoneId, doorId, routine) =>
        {
            var zone = AppResourceManager.Instance?.TryGetLoadedZone(zoneId);
            if (zone == null) return 0;
            int frames = 0;
            if (zone.DoorRoutines.TryGetValue(doorId, out var leaves))
            {
                var move = routine switch { "open" => leaves.Open, "clos" => leaves.Close, "into" => leaves.InitOpen, _ => leaves.InitClose };
                frames = move?.TotalFrames ?? 0;
            }
            // A door without leaf routines: its effect routine's own length (not the routines it starts, which run on).
            if (frames == 0 && zone.DoorDirectories.TryGetValue(doorId, out var directory) && zone.MapRoutines.TryGetRoutine(directory, routine, out var effect))
            {
                frames = effect.TotalFrames;
            }
            return frames;
        };
        Gordian.Engine.Events.EventDialogController.NameResolver = (kind, id) =>
        {
            var rm = AppResourceManager.Instance;
            return rm == null ? null : Gordian.Engine.Events.EventMessageNames.Resolve(rm, kind, id);
        };
        // S2C 0x029 battle messages worded from the client's basic-message table (file 7027, #335), read through the
        // file-id loader above on first use.
        var clientTables = new Gordian.Core.Resources.Tables.ClientMessageTables();
        Gordian.Engine.Ui.CombatLogFormatter.BattleMessages = id => clientTables.BattleMessages?.GetMessage(id);

        // /reloaddats (#374): re-index the VFS packs and read every DAT again.
        Gordian.Engine.Actions.PlayerActionService.DatReloader = Gordian.App.Services.DatReload.Reload;

        // Spells, job abilities and weapon skills by name (/ma, /ja, /ws and the Magic / Abilities windows, #240 / #353):
        // the client's spell and command tables with their name tables, read once per resource manager and again after
        // a VFS reload or /reloaddats (#374).
        object catalogGate = new();
        object? catalogSource = null;
        int catalogGeneration = -1;
        Gordian.Engine.Actions.ActionCatalog? catalog = null;
        Gordian.Engine.Actions.ActionCatalog.Provider = () =>
        {
            var rm = AppResourceManager.Instance;
            if (rm == null) return null;
            lock (catalogGate)
            {
                if (!ReferenceEquals(catalogSource, rm) || catalogGeneration != rm.CacheGeneration)
                {
                    catalogSource = rm;
                    catalogGeneration = rm.CacheGeneration;
                    catalog = Gordian.Engine.Actions.ActionCatalog.Load(rm);
                }
                return catalog;
            }
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
            Program.LogWindowingBackend(desktop.MainWindow);
            // Avalonia.Wayland ignores Window.Icon: every window gets the GordianXI icon as it opens (#687). The platform
            // check is repeated inside the handler: the analyzer (CA1416) does not carry the outer one into the lambda.
            if (System.OperatingSystem.IsLinux() && Gordian.App.Graphics.AvaloniaWaylandHandles.IsWayland(desktop.MainWindow))
                Avalonia.Controls.Window.WindowOpenedEvent.AddClassHandler<Avalonia.Controls.Window>((window, _) =>
                {
                    if (System.OperatingSystem.IsLinux()) Gordian.App.Graphics.WaylandWindowIcon.Apply(window);
                });
            // Window focus for the gamepad and the opt-in "play only while active" sound control: one tracker (#304).
            Gordian.App.Services.WindowFocusHook.Install(desktop, Gordian.App.Services.ViewportWindowManager.Default.WindowFocus);
            desktop.Exit += (_, _) =>
            {
                _zoneCollision?.Dispose();
                // Timers stop before the last window's graphics device goes (#697); Program.Main waits for that device.
                _zonePurger?.Dispose();
                Gordian.App.Audio.GameAudioService.Shutdown();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}