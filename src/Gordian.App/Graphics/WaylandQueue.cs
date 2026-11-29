// src/Gordian.App/Graphics/WaylandQueue.cs
using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using NWayland;
using NWayland.Interop;
using NWayland.Protocols.Wayland;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// A private event queue on Avalonia's <c>wl_display</c> with its own <c>wl_registry</c>, so our Wayland objects and
    /// their events never touch the queue Avalonia's Wayland thread dispatches (#687). Objects bound here, and the
    /// objects they create, stay on this queue. Built on NWayland's public bindings (MIT,
    /// https://github.com/kekekeks/NWayland), the ones Avalonia.Wayland itself uses. Used on the UI thread only.
    /// </summary>
    [SupportedOSPlatform("linux")]
    internal sealed class WaylandQueue : IDisposable
    {
        private readonly RegistryListener _globals = new();
        private readonly WlEventQueue _queue;
        private readonly WlRegistry _registry;

        private readonly WlDisplay _display;

        private WaylandQueue(WlDisplay display)
        {
            _display = display;
            _queue = display.CreateEventQueue();
            try
            {
                _registry = display.GetRegistry(_globals, _queue);
                _queue.Roundtrip();
            }
            catch
            {
                _queue.Dispose();
                throw;
            }
        }

        /// <summary>Makes the queue on <paramref name="display"/> and lists the compositor's globals (one roundtrip).</summary>
        public static WaylandQueue Create(WlDisplay display) =>
            new(display ?? throw new ArgumentNullException(nameof(display)));

        /// <summary>Whether the compositor offers <paramref name="interfaceName"/>.</summary>
        public bool Has(string interfaceName) => _globals.Globals.ContainsKey(interfaceName);

        /// <summary>
        /// Binds the compositor's <typeparamref name="T"/> at its version, but no higher than <paramref name="maxVersion"/>.
        /// Throws when the compositor does not offer it.
        /// </summary>
        public T Bind<T>(string interfaceName, uint maxVersion) where T : WlProxy, IWlProxyTypeDescriptorProvider
        {
            if (!_globals.Globals.TryGetValue(interfaceName, out var global))
                throw new InvalidOperationException($"The compositor has no {interfaceName}.");
            return _registry.Bind<T>(global.Name, Math.Min(global.Version, maxVersion));
        }

        /// <summary>
        /// Stops listening for globals once everything needed is bound: a queue nobody dispatches would otherwise collect
        /// every later global add and remove (an output or seat plugged in) for the process's life.
        /// </summary>
        public void CloseRegistry() => _registry.Dispose();

        /// <summary>Dispatches the events already read for this queue (objects without a listener drop theirs).</summary>
        public void DispatchPending() => _queue.DispatchPending();

        /// <summary>Sends the requests made so far.</summary>
        public void Flush() => _display.Flush();

        /// <summary>Drops the registry and the queue. Objects made on it must be destroyed first.</summary>
        public void Dispose()
        {
            _registry.Dispose();
            _queue.Dispose();
        }

        /// <summary>Collects the globals the registry announces.</summary>
        private sealed class RegistryListener : WlRegistry.Listener
        {
            public Dictionary<string, (uint Name, uint Version)> Globals { get; } = new();

            protected override void Global(WlRegistry eventSender, uint name, string @interface, uint version) =>
                Globals[@interface] = (name, version);
        }
    }
}
