// src/Gordian.Core/Animation/AnimationPoseBuffers.cs
using Gordian.Core.Resources.Graphics;

namespace Gordian.Core.Animation
{
    /// <summary>
    /// The pose arrays one character is evaluated into each frame (#724), kept by the renderer per character so drawing an
    /// animated crowd allocates no pose arrays: the playing (or cross-faded) clips, the walk or run under a moving swing, and
    /// the two joined (<see cref="LocomotionLayering.Combine"/>). A pose evaluated into them is valid until the character is
    /// evaluated again, so it is read within the frame, on the render thread.
    /// </summary>
    public sealed class AnimationPoseBuffers
    {
        /// <summary>The playing clip, or the cross-fade between the previous and current clips, with the reaction layers.</summary>
        public SkeletonPoseEvaluator.PoseBuffer Main { get; } = new();

        /// <summary>The locomotion under a moving swing.</summary>
        public SkeletonPoseEvaluator.PoseBuffer LowerBody { get; } = new();

        /// <summary>The swing joined onto the locomotion.</summary>
        public SkeletonPoseEvaluator.PoseBuffer Combined { get; } = new();
    }
}
