// src/Gordian.Engine/Graphics/KeyedActorEffects.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Graphics;

namespace Gordian.Engine.Graphics
{
    /// <summary>
    /// Effect instances the renderer runs on actors beside their models' own (<see cref="ActorEffectInstance"/>): a worn
    /// weapon's Afterglow (#8, keyed by actor and slot) and a geomancer's Indi- aura (#813, keyed by actor). Each key holds
    /// one instance while its source lasts and gets a new one when its effects change. A key not shown in a frame stops
    /// (<see cref="ActorEffectInstance.Stop"/>): its particles finish their lives on the actor if it is still drawn, and go
    /// with it at once if it is not.
    /// </summary>
    /// <typeparam name="TKey">What one instance stands for.</typeparam>
    public sealed class KeyedActorEffects<TKey> where TKey : notnull
    {
        /// <summary>One running instance and the actor it rides.</summary>
        public sealed class Attached
        {
            /// <summary>Runs <paramref name="instance"/> on actor <paramref name="serverId"/>.</summary>
            public Attached(uint serverId, ActorEffectInstance instance)
            {
                ServerId = serverId;
                Instance = instance ?? throw new ArgumentNullException(nameof(instance));
            }

            /// <summary>The actor it rides.</summary>
            public uint ServerId { get; }

            /// <summary>The running copy of the effects.</summary>
            public ActorEffectInstance Instance { get; }

            /// <summary>The scale it is drawn at, in world units, for effects drawn away from their model (an Indi- aura); 1 otherwise.</summary>
            public float Scale { get; set; } = 1f;
        }

        private readonly Dictionary<TKey, Attached> _live = new();
        private readonly List<Attached> _stopping = new();
        private readonly HashSet<TKey> _shown = new();
        private readonly List<TKey> _stale = new();

        /// <summary>The running instances, one per key shown in the last frame.</summary>
        public Dictionary<TKey, Attached>.ValueCollection Live => _live.Values;

        /// <summary>The stopped instances whose particles are still finishing (loop it by index: the renderer reads it every frame).</summary>
        public IReadOnlyList<Attached> Stopping => _stopping;

        /// <summary>Running and stopping instances.</summary>
        public int Count => _live.Count + _stopping.Count;

        /// <summary>
        /// Shows <paramref name="key"/> this frame (it does not stop at <see cref="EndFrame"/>) and returns its instance if it
        /// runs <paramref name="effects"/>, else null: there is none yet, or it ran other effects, which then stops. On null,
        /// <see cref="Attach"/> the new instance.
        /// </summary>
        public Attached? Show(TKey key, ActorEffectSet effects)
        {
            _shown.Add(key);
            if (!_live.TryGetValue(key, out var attached)) return null;
            if (ReferenceEquals(attached.Instance.Effects, effects)) return attached;
            _live.Remove(key);
            StopAttached(attached);
            return null;
        }

        /// <summary>Runs <paramref name="instance"/> for <paramref name="key"/> on actor <paramref name="serverId"/> (after <see cref="Show"/> returned none).</summary>
        public Attached Attach(TKey key, uint serverId, ActorEffectInstance instance)
        {
            var attached = new Attached(serverId, instance);
            _live[key] = attached;
            _shown.Add(key);
            return attached;
        }

        /// <summary>
        /// Ends the frame: each key not shown since the last call stops, its particles finishing on its actor if
        /// <paramref name="isDrawn"/> says it is still drawn; and a stopping instance whose particles are gone, or whose
        /// actor is no longer drawn, is dropped.
        /// </summary>
        public void EndFrame(Func<uint, bool> isDrawn)
        {
            ArgumentNullException.ThrowIfNull(isDrawn);
            _stale.Clear();
            foreach (var key in _live.Keys)
            {
                if (!_shown.Contains(key)) _stale.Add(key);
            }
            foreach (var key in _stale)
            {
                var attached = _live[key];
                _live.Remove(key);
                if (isDrawn(attached.ServerId)) StopAttached(attached);
            }
            _shown.Clear();
            for (int i = _stopping.Count - 1; i >= 0; i--)
            {
                var attached = _stopping[i];
                if (!attached.Instance.HasParticles || !isDrawn(attached.ServerId)) _stopping.RemoveAt(i);
            }
        }

        /// <summary>Forgets every instance at once (a zone change).</summary>
        public void Clear()
        {
            _live.Clear();
            _stopping.Clear();
            _shown.Clear();
        }

        private void StopAttached(Attached attached)
        {
            attached.Instance.Stop();
            if (attached.Instance.HasParticles) _stopping.Add(attached);
        }
    }
}
