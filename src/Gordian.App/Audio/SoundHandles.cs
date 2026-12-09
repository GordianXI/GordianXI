// src/Gordian.App/Audio/SoundHandles.cs
using System;
using System.Collections.Generic;

namespace Gordian.App.Audio
{
    /// <summary>
    /// The mixer handles of sounds that are stopped later by key (thread-safe): a cutscene's sound generators by file and
    /// generator, which a kill (op 0x1E) or the scene's reset stops, and the sounds an actor's action holds, by actor (#804:
    /// a chant's, stopped when the action ends). A sound is decoded on a worker before it has a handle, so a play takes a
    /// <see cref="Ticket"/> first: when its key was stopped meanwhile (a cast whose release arrived with its start, a kill
    /// in the same pass, a zone change), the new handle comes back to be stopped instead of kept.
    /// </summary>
    public sealed class SoundHandles<TKey> where TKey : notnull
    {
        private readonly object _lock = new();
        private readonly Dictionary<TKey, List<int>> _handles = new();
        private readonly Dictionary<TKey, int> _stops = new();
        private int _epoch;

        /// <summary>What a play must still match when its handle arrives: its key's stops and the registry's resets so far.</summary>
        public readonly record struct Ticket(TKey Key, int Stops, int Epoch);

        /// <summary>Takes a ticket before starting a sound for <paramref name="key"/>.</summary>
        public Ticket Begin(TKey key)
        {
            lock (_lock)
            {
                return new Ticket(key, _stops.GetValueOrDefault(key), _epoch);
            }
        }

        /// <summary>
        /// Keeps <paramref name="handle"/> under its ticket's key and returns the handles to stop now: none; the key's earlier
        /// ones with <paramref name="replace"/> (one sound per key, as a scene generator started again); or the new handle
        /// itself when the key was stopped since the ticket was taken.
        /// </summary>
        public IReadOnlyList<int> Add(Ticket ticket, int handle, bool replace)
        {
            lock (_lock)
            {
                if (ticket.Epoch != _epoch || _stops.GetValueOrDefault(ticket.Key) != ticket.Stops)
                {
                    return new[] { handle };
                }

                if (!_handles.TryGetValue(ticket.Key, out List<int>? handles))
                {
                    _handles[ticket.Key] = handles = new List<int>();
                }

                int[] replaced = replace ? handles.ToArray() : Array.Empty<int>();
                if (replace)
                {
                    handles.Clear();
                }

                handles.Add(handle);
                return replaced;
            }
        }

        /// <summary>Stops <paramref name="key"/>: returns its handles to stop, and a sound still decoding for it will come back too.</summary>
        public IReadOnlyList<int> Stop(TKey key)
        {
            lock (_lock)
            {
                _stops[key] = _stops.GetValueOrDefault(key) + 1;
                return _handles.Remove(key, out List<int>? handles) ? handles : Array.Empty<int>();
            }
        }

        /// <summary>Forgets <paramref name="handle"/> if it is still kept under <paramref name="key"/> (its time ran out).</summary>
        public void Forget(TKey key, int handle)
        {
            lock (_lock)
            {
                if (_handles.TryGetValue(key, out List<int>? handles) && handles.Remove(handle) && handles.Count == 0)
                {
                    _handles.Remove(key);
                }
            }
        }

        /// <summary>
        /// Forgets every handle <paramref name="isPlaying"/> says has ended, and the keys left with none: the sounds kept
        /// for a stop that never comes (#876: a generator's sound whose action was cut short before its kill).
        /// </summary>
        public void ForgetEnded(Func<int, bool> isPlaying)
        {
            ArgumentNullException.ThrowIfNull(isPlaying);
            lock (_lock)
            {
                List<TKey>? empty = null;
                foreach (var (key, handles) in _handles)
                {
                    handles.RemoveAll(h => !isPlaying(h));
                    if (handles.Count == 0) (empty ??= new List<TKey>()).Add(key);
                }

                if (empty != null)
                {
                    foreach (TKey key in empty) _handles.Remove(key);
                }
            }
        }

        /// <summary>Stops every key (a new scene, a zone change, a session switch): returns every handle to stop.</summary>
        public IReadOnlyList<int> StopAll()
        {
            lock (_lock)
            {
                _epoch++;
                _stops.Clear();
                var all = new List<int>();
                foreach (List<int> handles in _handles.Values)
                {
                    all.AddRange(handles);
                }

                _handles.Clear();
                return all;
            }
        }
    }
}
