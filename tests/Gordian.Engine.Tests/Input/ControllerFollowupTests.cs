using System;
using System.Linq;
using Gordian.Core.Network;
using Gordian.Core.World;
using Gordian.Engine.Input;
using Gordian.Engine.Sessions;
using Xunit;

namespace Gordian.Engine.Tests.Input;

public class ControllerFollowupTests
{
    /// <summary>
    /// D-pad Up / Down walk your party, then the alliance's other parties in window order (#674), skipping members not in
    /// the zone, and wrap.
    /// </summary>
    [Theory]
    [InlineData(GamepadButton.DPadDown)]
    [InlineData(GamepadButton.DPadUp)]
    public void VerticalDPad_NoTarget_SelectsSelf_ThenCyclesPartyAndAlliance(GamepadButton button)
    {
        var hub = new InputProfileHub(InputProfile.CreateCompact());
        using var session = Session(hub);
        session.World.UpsertEntity(new PlayerEntity(2, 2) { Name = "Second", IsSpawned = true });
        session.World.UpsertEntity(new PlayerEntity(3, 3) { Name = "Third", IsSpawned = true });
        session.World.UpsertEntity(new PlayerEntity(4, 4) { Name = "AllianceA1", IsSpawned = true });
        session.World.UpsertEntity(new PlayerEntity(6, 6) { Name = "AllianceA3", IsSpawned = true });
        session.World.UpsertEntity(new PlayerEntity(8, 8) { Name = "AllianceB1", IsSpawned = true });
        session.World.UpsertEntity(new PlayerEntity(9, 9) { Name = "Stranger", IsSpawned = true });
        session.Party.UpsertMember(new PartyMember { ServerId = 1, MemberNumber = 0 });
        session.Party.UpsertMember(new PartyMember { ServerId = 3, MemberNumber = 2 });
        session.Party.UpsertMember(new PartyMember { ServerId = 2, MemberNumber = 1 });
        session.Party.UpsertMember(new PartyMember { ServerId = 5, MemberNumber = 3 }); // absent from zone
        // The lower alliance window's party, listed before the upper's: the order still follows the windows.
        session.Party.UpsertMember(new PartyMember { ServerId = 8, MemberNumber = 0, PartyNumber = 2 });
        session.Party.UpsertMember(new PartyMember { ServerId = 6, MemberNumber = 2, PartyNumber = 1 });
        session.Party.UpsertMember(new PartyMember { ServerId = 7, MemberNumber = 1, PartyNumber = 1 }); // absent from zone
        session.Party.UpsertMember(new PartyMember { ServerId = 4, MemberNumber = 0, PartyNumber = 1 });
        uint[] down = { 1, 2, 3, 4, 6, 8, 1 };
        uint[] expected = button == GamepadButton.DPadDown ? down : new uint[] { 1, 8, 6, 4, 3, 2, 1 };
        foreach (uint id in expected)
        {
            Press(session, button);
            Assert.Equal(id, session.ActionService.CurrentTarget?.ServerId);
        }
        session.ActionService.SetTargetByServerId(9); // a target outside the alliance starts at self
        Press(session, button);
        Assert.Equal(1u, session.ActionService.CurrentTarget?.ServerId);
    }

    /// <summary>
    /// When another member holds slot 0 (they led, or joined first), D-pad Down still goes down the window's rows: you on
    /// the top row, then the others in slot order (#1078).
    /// </summary>
    [Fact]
    public void VerticalDPad_StartsOnYourTopRow_WhenAnotherMemberHoldsSlotZero()
    {
        using var session = Session(new InputProfileHub(InputProfile.CreateCompact()));
        session.World.UpsertEntity(new PlayerEntity(2, 2) { Name = "Leader", IsSpawned = true });
        session.World.UpsertEntity(new PlayerEntity(3, 3) { Name = "Third", IsSpawned = true });
        session.Party.UpsertMember(new PartyMember { ServerId = 2, MemberNumber = 0, IsLeader = true });
        session.Party.UpsertMember(new PartyMember { ServerId = 1, MemberNumber = 1 });
        session.Party.UpsertMember(new PartyMember { ServerId = 3, MemberNumber = 2 });
        foreach (uint id in new uint[] { 1, 2, 3, 1 })
        {
            Press(session, GamepadButton.DPadDown);
            Assert.Equal(id, session.ActionService.CurrentTarget?.ServerId);
        }
    }

    /// <summary>
    /// The party list's cursor arrow (#675, round 2): on the current target's row in your party or the alliance, however it
    /// was targeted; the sub-target cursor's member while that is up.
    /// </summary>
    [Fact]
    public void PartyListCursor_FollowsTheTarget_HoweverItWasPicked()
    {
        using var session = Session(new InputProfileHub(InputProfile.CreateCompact()));
        session.World.UpsertEntity(new PlayerEntity(2, 2) { Name = "Second", IsSpawned = true });
        session.World.UpsertEntity(new PlayerEntity(4, 4) { Name = "Alliance", IsSpawned = true });
        session.Party.UpsertMember(new PartyMember { ServerId = 1, MemberNumber = 0 });
        session.Party.UpsertMember(new PartyMember { ServerId = 2, MemberNumber = 1 });
        session.Party.UpsertMember(new PartyMember { ServerId = 4, MemberNumber = 0, PartyNumber = 1 });
        var actions = session.ActionService;
        Assert.Equal(0u, actions.PartyListCursorId);

        Press(session, GamepadButton.DPadDown);
        Assert.Equal(1u, actions.PartyListCursorId);
        Press(session, GamepadButton.DPadDown);
        Press(session, GamepadButton.DPadDown);
        Assert.Equal(4u, actions.PartyListCursorId); // an alliance window's row

        // F2, a click or Tab: the arrow follows the target all the same.
        Assert.True(actions.SetTargetByPartySlot(1));
        Assert.Equal(2u, actions.PartyListCursorId);
        actions.SetTargetByServerId(4);
        Assert.Equal(4u, actions.PartyListCursorId);

        // The sub-target cursor's member has it while the cursor is up.
        Assert.True(actions.BeginSubTarget("Fixture", Gordian.Engine.Actions.ActionTargetFlags.Self | Gordian.Engine.Actions.ActionTargetFlags.Party,
            _ => throw new InvalidOperationException("Selection must not execute an action"), walksYou: true).Success);
        Press(session, GamepadButton.DPadDown);
        Assert.Equal(actions.SubTargeting!.Current.ServerId, actions.PartyListCursorId);
        actions.CancelSubTarget();
        Assert.Equal(4u, actions.PartyListCursorId); // back on the target

        actions.ClearTarget();
        Assert.Equal(0u, actions.PartyListCursorId);
    }

    /// <summary>
    /// D-pad Up / Down in an action's sub-target cursor (a Cure on a party or alliance member, #675 round 2) walk the party
    /// and alliance windows' rows as outside it: yourself included, members not in the zone skipped, Up reversed, wrapping.
    /// </summary>
    [Theory]
    [InlineData(GamepadButton.DPadDown)]
    [InlineData(GamepadButton.DPadUp)]
    public void VerticalDPad_InTheSubTargetCursor_WalksThePartyAndAllianceRows(GamepadButton button)
    {
        using var session = Session(new InputProfileHub(InputProfile.CreateCompact()));
        session.World.UpsertEntity(new PlayerEntity(2, 2) { Name = "Second", IsSpawned = true });
        session.World.UpsertEntity(new PlayerEntity(3, 3) { Name = "Third", IsSpawned = true });
        session.World.UpsertEntity(new PlayerEntity(4, 4) { Name = "AllianceA1", IsSpawned = true });
        session.World.UpsertEntity(new PlayerEntity(9, 9) { Name = "Stranger", IsSpawned = true });
        session.Party.UpsertMember(new PartyMember { ServerId = 1, MemberNumber = 0 });
        session.Party.UpsertMember(new PartyMember { ServerId = 3, MemberNumber = 2 });
        session.Party.UpsertMember(new PartyMember { ServerId = 2, MemberNumber = 1 });
        session.Party.UpsertMember(new PartyMember { ServerId = 5, MemberNumber = 3 }); // absent from zone
        session.Party.UpsertMember(new PartyMember { ServerId = 4, MemberNumber = 0, PartyNumber = 1 });
        var actions = session.ActionService;
        var cure = Gordian.Engine.Actions.ActionTargetFlags.Self | Gordian.Engine.Actions.ActionTargetFlags.Party
            | Gordian.Engine.Actions.ActionTargetFlags.Alliance | Gordian.Engine.Actions.ActionTargetFlags.Outsider;
        actions.SetTargetByServerId(3);
        Assert.True(actions.BeginSubTarget("Cure", cure, _ => throw new InvalidOperationException("Selection must not execute an action")).Success);
        Assert.Equal(3u, actions.SubTargeting!.Current.ServerId);

        uint[] expected = button == GamepadButton.DPadDown ? new uint[] { 4, 1, 2, 3, 4 } : new uint[] { 2, 1, 4, 3, 2 };
        foreach (uint id in expected)
        {
            Press(session, button);
            Assert.Equal(id, actions.SubTargeting!.Current.ServerId);
        }
        Assert.True(actions.MoveSubTarget(9)); // from someone off the lists, the walk starts on yourself
        Assert.Equal(1u, actions.StepAllianceSubTarget(1));
        Press(session, button);
        Assert.Equal(1u, actions.SubTargeting!.Current.ServerId);
    }

    [Fact]
    public void Migration_PreservesLaterFixedSlotChoice_AndCustomChords()
    {
        var profile = InputProfile.CreateCompact();
        // Simulate pre-correction defaults without using an owner's settings.
        profile.Bindings.Remove(InputAction.TargetPartyUp);
        profile.Bindings.Remove(InputAction.TargetPartyDown);
        profile.Bind(InputAction.TargetParty1, new InputChord(GamepadButton.DPadUp));
        profile.Bind(InputAction.TargetParty2, new InputChord(GamepadButton.DPadDown));
        profile.Bind(InputAction.TargetParty1, new InputChord(GamepadButton.RightThumb, InputModifiers.Control));
        profile.GamepadSettings.CameraSensitivityY = 2.5f;
        // Incoming old-default D-pad profiles can also contain explicit custom shoulders.
        var autorun = Function(InputAction.ToggleAutorun);
        GamepadAssignments.Assign(profile, autorun, GamepadButton.LeftShoulder);
        profile = InputProfile.FromJson(profile.SaveToJson());
        Assert.Equal("LB", GamepadAssignments.Describe(profile, autorun));
        using (var session = Session(new InputProfileHub(profile)))
        {
            Press(session, GamepadButton.RightShoulder);
            Assert.False(session.InputState.AutorunActive);
            Press(session, GamepadButton.LeftShoulder);
            Assert.True(session.InputState.AutorunActive);
            Press(session, GamepadButton.LeftShoulder);
            Assert.False(session.InputState.AutorunActive);
            Press(session, GamepadButton.DPadDown);
            Assert.Equal(1u, session.ActionService.CurrentTarget?.ServerId);
        }
        Assert.True(profile.TryGetAction(new InputChord(GamepadButton.DPadDown), out var action));
        Assert.Equal(InputAction.TargetPartyDown, action);
        Assert.Contains(new InputChord(GordianKey.F3), profile.GetChords(InputAction.TargetParty2));
        Assert.Contains(new InputChord(GamepadButton.RightThumb, InputModifiers.Control), profile.GetChords(InputAction.TargetParty1));
        Assert.Equal(2.5f, profile.GamepadSettings.CameraSensitivityY);
        // An explicit fixed-slot choice after migration must not become cycling on reload/session copy.
        profile.Unbind(InputAction.TargetPartyDown, new InputChord(GamepadButton.DPadDown));
        profile.Bind(InputAction.TargetParty2, new InputChord(GamepadButton.DPadDown));
        profile = InputProfile.FromJson(profile.SaveToJson());
        Assert.True(profile.TryGetAction(new InputChord(GamepadButton.DPadDown), out action));
        Assert.Equal(InputAction.TargetParty2, action);
    }

    [Theory]
    [InlineData(GamepadButton.DPadUp)]
    [InlineData(GamepadButton.DPadDown)]
    public void SoloAndMacroContext_KeepPartyTargetingScoped(GamepadButton button)
    {
        var profile = InputProfile.CreateCompact();
        using var session = Session(new InputProfileHub(profile));
        Press(session, button);
        Assert.Equal(1u, session.ActionService.CurrentTarget?.ServerId);
        session.ActionService.ClearTarget();
        Press(session, button | GamepadButton.LeftTrigger);
        Assert.Null(session.ActionService.CurrentTarget);
        Assert.True(profile.TryGetAction(new InputChord(button), menuContext: true, out var action));
        Assert.Equal(button == GamepadButton.DPadUp ? InputAction.MenuUp : InputAction.MenuDown, action);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShoulderLabel_MatchesEffectiveBinding_AfterSessionRefreshAndDiskReload(bool custom)
    {
        var profile = InputProfile.CreateCompact();
        var hub = new InputProfileHub(profile);
        using var session = Session(hub);
        var function = Function(InputAction.ToggleAutorun);
        if (custom) hub.Edit(p => GamepadAssignments.Assign(p, function, GamepadButton.LeftShoulder));
        var expectedButton = custom ? GamepadButton.LeftShoulder : GamepadButton.RightShoulder;
        Assert.Equal(custom ? "LB" : "RB", GamepadAssignments.Describe(hub.Profile, function));
        Press(session, expectedButton);
        Assert.True(session.InputState.AutorunActive);
        Press(session, expectedButton);
        Assert.False(session.InputState.AutorunActive);
        Press(session, custom ? GamepadButton.RightShoulder : GamepadButton.LeftShoulder);
        Assert.False(session.InputState.AutorunActive);
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "controller-" + Guid.NewGuid() + ".json");
        try
        {
            hub.Profile.SaveToFile(path);
            hub.SetProfile(InputProfile.LoadOrCreate(path));
            Assert.Equal(custom ? "LB" : "RB", GamepadAssignments.Describe(hub.Profile, function));
            Press(session, expectedButton);
            Assert.True(session.InputState.AutorunActive);
            Press(session, expectedButton); // off
            Press(session, expectedButton | GamepadButton.RightTrigger);
            Assert.False(session.InputState.AutorunActive); // macro palette consumes shoulders
        }
        finally { System.IO.File.Delete(path); }
    }

    [Fact]
    public void CustomVerticalBindingAndFixedKeyboardSlots_ArePreserved()
    {
        var profile = InputProfile.CreateCompact();
        GamepadAssignments.Assign(profile, Function(InputAction.TargetPartyDown), GamepadButton.RightShoulder);
        var hub = new InputProfileHub(profile);
        using var session = Session(hub);
        Press(session, GamepadButton.RightShoulder);
        Assert.Equal(1u, session.ActionService.CurrentTarget?.ServerId);
        Assert.False(session.InputState.AutorunActive);
        Assert.Equal("RB", GamepadAssignments.Describe(hub.Profile, Function(InputAction.TargetPartyDown)));
        Assert.True(profile.TryGetAction(new InputChord(GordianKey.F3), out var action));
        Assert.Equal(InputAction.TargetParty2, action);
        var old = InputProfile.CreateCompact();
        old.Bindings.Remove(InputAction.TargetPartyUp);
        old.Bindings.Remove(InputAction.TargetPartyDown);
        old.Bind(InputAction.ToggleWalkRun, new InputChord(GamepadButton.DPadDown));
        old.Bind(InputAction.TargetParty2, new InputChord(GamepadButton.RightThumb));
        var loaded = InputProfile.FromJson(old.SaveToJson());
        Assert.Contains(new InputChord(GamepadButton.RightThumb), loaded.GetChords(InputAction.TargetParty2));
        Assert.True(loaded.TryGetAction(new InputChord(GamepadButton.DPadDown), out action));
        Assert.Equal(InputAction.ToggleWalkRun, action);
    }

    [Fact]
    public void SubTargetCursor_UsesMenuDirection_WithoutChangingMainTarget()
    {
        using var session = Session(new InputProfileHub(InputProfile.CreateCompact()));
        session.World.UpsertEntity(new PlayerEntity(2, 2) { Name = "Second", IsSpawned = true });
        session.Party.UpsertMember(new PartyMember { ServerId = 1, MemberNumber = 0 });
        session.Party.UpsertMember(new PartyMember { ServerId = 2, MemberNumber = 1 });
        session.ActionService.SetTargetByServerId(1);
        Assert.True(session.ActionService.BeginSubTarget("Fixture", Gordian.Engine.Actions.ActionTargetFlags.Self | Gordian.Engine.Actions.ActionTargetFlags.Party,
            _ => throw new InvalidOperationException("Selection must not execute an action"), walksYou: true).Success); // a Party menu cursor
        Press(session, GamepadButton.DPadDown);
        Assert.Equal(2u, session.ActionService.SubTargeting?.Current.ServerId);
        Assert.Equal(1u, session.ActionService.CurrentTarget?.ServerId);
        Press(session, GamepadButton.DPadUp);
        Assert.Equal(1u, session.ActionService.SubTargeting?.Current.ServerId);
    }

    /// <summary>The cursor's direction keys leave you and never come back to you (#811): a second press stays on the one other entity.</summary>
    [Fact]
    public void SubTargetCursor_DirectionKeys_NeverComeBackToYou()
    {
        using var session = Session(new InputProfileHub(InputProfile.CreateCompact()));
        session.World.UpsertEntity(new PlayerEntity(2, 2) { Name = "Stranger", IsSpawned = true, Position = new System.Numerics.Vector3(0, 0, 4) });
        Assert.True(session.ActionService.BeginSubTarget("Fixture", Gordian.Engine.Actions.ActionTargetFlags.Self | Gordian.Engine.Actions.ActionTargetFlags.Outsider,
            _ => throw new InvalidOperationException("Selection must not execute an action")).Success);
        Assert.Equal(1u, session.ActionService.SubTargeting?.Current.ServerId);
        Press(session, GamepadButton.DPadRight);
        Assert.Equal(2u, session.ActionService.SubTargeting?.Current.ServerId);
        Press(session, GamepadButton.DPadRight);
        Assert.Equal(2u, session.ActionService.SubTargeting?.Current.ServerId);
    }

    private static GamepadFunction Function(InputAction action) => GamepadAssignments.Functions.Single(f => f.Actions.Contains(action));

    internal static CharacterSession Session(InputProfileHub hub)
    {
        var session = new CharacterSession("ControllerFixture_" + Guid.NewGuid().ToString("N"), 1,
            "fixture", new SessionNetworkManager("127.0.0.1", 54230), hub);
        session.LocalPlayer.ServerId = 1;
        session.World.UpsertEntity(new PlayerEntity(1, 1) { Name = "Self", IsSpawned = true });
        return session;
    }

    internal static void Press(CharacterSession session, GamepadButton button)
    {
        session.InputState.SetGamepadState(new GamepadState(true, GamepadButton.None, default, default, 0, 0));
        session.Locomotion.Update(TimeSpan.FromMilliseconds(16));
        session.InputState.SetGamepadState(new GamepadState(true, button, default, default, 0, 0));
        session.Locomotion.Update(TimeSpan.FromMilliseconds(16));
    }
}
