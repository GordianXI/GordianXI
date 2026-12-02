// tests/Gordian.Core.Tests/Shared/StateModelBuilder.cs
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;

namespace Gordian.Tests.Shared
{
    /// <summary>Synthetic models that follow the server's state (#582, #710) for the state routine and effect tests. Compiled into both test projects.</summary>
    internal static class StateModelBuilder
    {
        /// <summary>A clip of <paramref name="seconds"/> at 30 frames a second.</summary>
        internal static AnimationClip Clip(string name, float seconds) => new()
        {
            Name = name,
            KeyFrameDuration = 1f,
            NumFrames = (int)(seconds * 30f) + 1
        };

        /// <summary>
        /// A treasure casket's shape (the blue casket, model 965, file 2265): state-driven (<c>ids0</c>); <c>mse1</c> links its
        /// opening <c>sp00</c> (op 0x57), which plays <c>op0</c> and links the glow <c>ef00</c> at tick 24 (op 0x03), a routine
        /// of its own DAT that plays the chime and starts a generator (op 0x02); <c>mse2</c> goes straight to <c>ids2</c>,
        /// which sets the open stance like <c>ids1</c> (op 0x8C). It rests closed on <c>idl0</c> and open on <c>1dl0</c>.
        /// </summary>
        internal static EntityModel Casket()
        {
            var model = new EntityModel { Name = "Casket" };
            foreach (var name in new[] { "idl0", "1dl0" }) model.Animations[name] = Clip(name, 1f);
            model.Animations["op0"] = Clip("op0", 1.56f);
            void Add(string name, byte[] payload) => model.RawMotionRoutines[name] = MotionRoutineDecoder.Decode(payload, name)!;
            byte[] openStance = MotionRoutineBuilder.Command(0x8C, 3, 0, 0);
            openStance[8] = 1;
            Add("ids0", MotionRoutineBuilder.Routine(2, MotionRoutineBuilder.Link(0x03, "kill", 0)));
            Add("ids1", MotionRoutineBuilder.Routine(2, MotionRoutineBuilder.Link(0x03, "kill", 0)));
            Add("ids2", MotionRoutineBuilder.Routine(2, openStance));
            Add("mse1", MotionRoutineBuilder.Routine(8, MotionRoutineBuilder.Link(0x57, "sp00", 6)));
            Add("mse2", MotionRoutineBuilder.Routine(6, MotionRoutineBuilder.Link(0x57, "ids2", 5)));
            Add("sp00", MotionRoutineBuilder.Routine(120,
                MotionRoutineBuilder.PlayClip("op0?", 24, 93, 0, 0, 1),
                MotionRoutineBuilder.Link(0x03, "ef00", 0)));
            Add("ef00", MotionRoutineBuilder.Routine(60,
                MotionRoutineBuilder.Command(0x0A, 3, 0, 0, "6037"),
                MotionRoutineBuilder.Command(0x02, 4, 10, 50, "gl00")));
            model.RebuildMotionRoutines();
            return model;
        }
    }
}
