// src/Gordian.App/Graphics/GpuTextureCache.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources.Graphics;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Thread-safe GPU texture, texture view, and resource set cache for Veldrid rendering.
    /// Converts CPU DecodedTexture buffers to GPU textures and manages bilinear samplers.
    /// Clean-room implementation referencing FFXI texture resolution conventions.
    /// </summary>
    public sealed class GpuTextureCache : IDisposable
    {
        private readonly GraphicsDevice _gd;
        private readonly ResourceLayout _textureLayout;
        private Sampler _sampler;
        private TextureSampling _sampling = TextureSampling.Default;

        /// <summary>Uploads by texture source (DAT and section), shared by every texture decoded from it.</summary>
        private readonly ConcurrentDictionary<string, (Texture Tex, TextureView View, ResourceSet Set)> _bySource = new(StringComparer.Ordinal);

        /// <summary>Every upload by its resource set, for eviction and disposal.</summary>
        private readonly ConcurrentDictionary<ResourceSet, (Texture Tex, TextureView View, ResourceSet Set)> _uploads = new(ReferenceEqualityComparer.Instance);

        /// <summary>Texture names already reported missing (logged once each).</summary>
        private readonly ConcurrentDictionary<string, byte> _missing = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Resource sets by decoded texture instance (<see cref="GetOrCreateResourceSet(DecodedTexture)"/>).</summary>
        private readonly ConcurrentDictionary<DecodedTexture, ResourceSet> _byTexture = new(ReferenceEqualityComparer.Instance);

        /// <summary>Uploads <see cref="RetainOnly"/> dropped, disposed at its next call: a frame in flight may still read them.</summary>
        private readonly List<(Texture Tex, TextureView View, ResourceSet Set)> _retired = new();

        private Texture _defaultTexture = null!;
        private TextureView _defaultTextureView = null!;
        private ResourceSet _defaultResourceSet = null!;
        private Texture _defaultWaterTexture = null!;
        private TextureView _defaultWaterTextureView = null!;
        private ResourceSet _defaultWaterResourceSet = null!;
        private Texture _neutralTexture = null!;
        private TextureView _neutralTextureView = null!;
        private ResourceSet _neutralResourceSet = null!;
        private bool _disposed;

        public ResourceSet DefaultResourceSet => _defaultResourceSet;
        public ResourceSet DefaultWaterResourceSet => _defaultWaterResourceSet;

        /// <summary>
        /// Neutral 0x80 grey 1x1 texture (all channels) bound for untextured particle geometry such as the sun dome and
        /// moon halo. The particle stage doubles the texel, so grey is neutral; white would double color and alpha.
        /// Default particle texel referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer,
        /// ui/js/particleDrawer.js default texture).
        /// </summary>
        public ResourceSet NeutralResourceSet => _neutralResourceSet;
        public Sampler Sampler => _sampler;

        public GpuTextureCache(GraphicsDevice gd, ResourceLayout textureLayout)
        {
            _gd = gd ?? throw new ArgumentNullException(nameof(gd));
            _textureLayout = textureLayout ?? throw new ArgumentNullException(nameof(textureLayout));

            var factory = _gd.ResourceFactory;

            // Shared trilinear / anisotropic sampler with wrap addressing (standard for repeating terrain/dungeon tiles).
            _sampler = factory.CreateSampler(SamplerFor(_sampling));

            CreateDefaultTexture();
            CreateDefaultWaterTexture();

            _neutralTexture = factory.CreateTexture(TextureDescription.Texture2D(1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
            _gd.UpdateTexture(_neutralTexture, new byte[] { 0x80, 0x80, 0x80, 0x80 }, 0, 0, 0, 1, 1, 1, 0, 0);
            _neutralTextureView = factory.CreateTextureView(_neutralTexture);
            _neutralResourceSet = factory.CreateResourceSet(new ResourceSetDescription(_textureLayout, _neutralTextureView, _sampler));
        }

        /// <summary>The sampling the cache's sampler uses (<see cref="ApplySampling"/>).</summary>
        public TextureSampling Sampling => _sampling;

        /// <summary>
        /// The sampler for a <see cref="TextureSampling"/>: anisotropic (or trilinear at 1x) with wrap addressing, at most
        /// <see cref="TextureSampling.MipLevels"/> levels below the base (0 samples the base only: mipmapping off).
        /// </summary>
        internal static SamplerDescription SamplerFor(TextureSampling sampling) => new(
            SamplerAddressMode.Wrap,
            SamplerAddressMode.Wrap,
            SamplerAddressMode.Wrap,
            sampling.Anisotropy > 1 ? SamplerFilter.Anisotropic : SamplerFilter.MinLinear_MagLinear_MipLinear,
            ComparisonKind.Never,
            maximumAnisotropy: (uint)Math.Clamp(sampling.Anisotropy, 1, 16),
            minimumLod: 0,
            maximumLod: (uint)Math.Max(0, sampling.MipLevels),
            lodBias: sampling.MipLevels > 0 ? sampling.LodBias : 0,
            borderColor: SamplerBorderColor.TransparentBlack);

        /// <summary>
        /// Switches every upload to a new sampler (a Settings change or a render scale change, #743). Resource sets bind
        /// their sampler, so each upload gets a new set with the same texture view; callers look the sets up per draw, so
        /// the next frame draws with them. Call under the device lock. The old sets and sampler are disposed after
        /// <see cref="GraphicsDevice.WaitForIdle"/>: the cache is shared by every window, so no one window's
        /// <see cref="FrameUploadRing.DisposeLater"/> knows when the others' frames are done (Vulkan frees a resource in
        /// flight under the GPU). The wait is one stall on a rare change, never per frame. Returns false when unchanged.
        /// </summary>
        public bool ApplySampling(TextureSampling sampling)
        {
            sampling = sampling with
            {
                Anisotropy = TextureSampling.SnapAnisotropy(sampling.Anisotropy),
                MipLevels = TextureSampling.ClampMipLevels(sampling.MipLevels),
            };
            if (_disposed || sampling == _sampling) return false;
            var factory = _gd.ResourceFactory;
            var oldSampler = _sampler;
            var retired = new List<IDisposable>();
            _sampler = factory.CreateSampler(SamplerFor(sampling));
            _sampling = sampling;

            var replaced = new Dictionary<ResourceSet, ResourceSet>(ReferenceEqualityComparer.Instance);
            ResourceSet Rebind(ResourceSet old, TextureView view)
            {
                var set = factory.CreateResourceSet(new ResourceSetDescription(_textureLayout, view, _sampler));
                replaced[old] = set;
                retired.Add(old);
                return set;
            }
            _defaultResourceSet = Rebind(_defaultResourceSet, _defaultTextureView);
            _defaultWaterResourceSet = Rebind(_defaultWaterResourceSet, _defaultWaterTextureView);
            _neutralResourceSet = Rebind(_neutralResourceSet, _neutralTextureView);
            foreach (var entry in _uploads.Values.ToList())
            {
                var set = Rebind(entry.Set, entry.View);
                _uploads.TryRemove(entry.Set, out _);
                _uploads[set] = (entry.Tex, entry.View, set);
            }
            foreach (var (source, entry) in _bySource.ToList())
            {
                if (replaced.TryGetValue(entry.Set, out var set)) _bySource[source] = (entry.Tex, entry.View, set);
            }
            foreach (var (texture, old) in _byTexture.ToList())
            {
                if (replaced.TryGetValue(old, out var set)) _byTexture[texture] = set;
            }

            _gd.WaitForIdle();
            foreach (var resource in retired) resource.Dispose();
            oldSampler.Dispose();
            GordianLog.Info(LogCategories.GpuTex, $"Texture sampling now {sampling.Anisotropy}x anisotropic, mip levels {(sampling.MipLevels == 0 ? "off" : sampling.MipLevels.ToString())}, LOD bias {sampling.LodBias} ({_uploads.Count} uploads rebound).");
            return true;
        }

        /// <summary>
        /// The GPU bytes a texture's upload takes: the base and its mip chain (about 4/3 of the base, #743).
        /// </summary>
        public static long UploadBytes(DecodedTexture texture)
        {
            int width = Math.Max(1, texture.Width), height = Math.Max(1, texture.Height);
            return (long)width * height * 4 + TextureMipChain.BytesBelowBase(width, height);
        }

        private void CreateDefaultTexture()
        {
            var factory = _gd.ResourceFactory;

            // 2x2 neutral checkerboard fallback texture (light-gray and white)
            _defaultTexture = factory.CreateTexture(TextureDescription.Texture2D(
                2, 2, 1, 1,
                PixelFormat.R8_G8_B8_A8_UNorm,
                TextureUsage.Sampled));

            byte[] defaultPixels =
            {
                210, 210, 215, 255,   240, 240, 245, 255,
                240, 240, 245, 255,   210, 210, 215, 255
            };

            _gd.UpdateTexture(_defaultTexture, defaultPixels, 0, 0, 0, 2, 2, 1, 0, 0);

            _defaultTextureView = factory.CreateTextureView(_defaultTexture);
            _defaultResourceSet = factory.CreateResourceSet(new ResourceSetDescription(
                _textureLayout,
                _defaultTextureView,
                _sampler));
        }

        private void CreateDefaultWaterTexture()
        {
            var factory = _gd.ResourceFactory;
            const uint width = 128;
            const uint height = 128;

            // 128x128 seamless procedural water normal/ripple texture with authentic ocean crests
            _defaultWaterTexture = factory.CreateTexture(TextureDescription.Texture2D(
                width, height, 1, 1,
                PixelFormat.R8_G8_B8_A8_UNorm,
                TextureUsage.Sampled));

            byte[] waterPixels = new byte[width * height * 4];
            const float tau = MathF.PI * 2f;

            for (uint y = 0; y < height; y++)
            {
                float ny = (float)y / height;
                for (uint x = 0; x < width; x++)
                {
                    float nx = (float)x / width;
                    // Superimposed harmonic sines ensuring seamless periodicity across [0, 1]
                    float w1 = MathF.Sin(tau * (nx * 3f + ny * 2f));
                    float w2 = MathF.Sin(tau * (nx * 2f - ny * 4f));
                    float w3 = MathF.Cos(tau * (nx * 5f + ny * 3f));
                    float combined = (w1 + w2 + w3) / 3f; // [-1, 1]
                    float ripple = (combined + 1f) * 0.5f; // [0, 1]

                    // Authentic FFXI coastal ocean palette matching DAT umi1 texture with sharp wave crests and deep troughs
                    float crest = MathF.Pow(ripple, 3.0f);
                    byte r = (byte)Math.Clamp(28 + (int)(ripple * 45 + crest * 110), 0, 255);
                    byte g = (byte)Math.Clamp(52 + (int)(ripple * 60 + crest * 130), 0, 255);
                    byte b = (byte)Math.Clamp(78 + (int)(ripple * 80 + crest * 155), 0, 255);
                    byte a = (byte)Math.Clamp(110 + (int)(ripple * 50 + crest * 80), 0, 255);

                    int offset = (int)((y * width + x) * 4);
                    waterPixels[offset] = r;
                    waterPixels[offset + 1] = g;
                    waterPixels[offset + 2] = b;
                    waterPixels[offset + 3] = a;
                }
            }

            _gd.UpdateTexture(_defaultWaterTexture, waterPixels, 0, 0, 0, width, height, 1, 0, 0);
            _defaultWaterTextureView = factory.CreateTextureView(_defaultWaterTexture);
            _defaultWaterResourceSet = factory.CreateResourceSet(new ResourceSetDescription(
                _textureLayout,
                _defaultWaterTextureView,
                _sampler));
        }

        /// <summary>
        /// The texture a submesh names in a decoded texture table: the exact name, else the first whose name ends with
        /// it (or it with theirs). Null when none matches. A name is only meaningful inside its own table.
        /// </summary>
        public static DecodedTexture? Resolve(string? textureName, IReadOnlyDictionary<string, DecodedTexture>? decodedTextures)
        {
            if (string.IsNullOrWhiteSpace(textureName) || decodedTextures == null) return null;
            string cleanKey = textureName.Trim();
            if (decodedTextures.TryGetValue(cleanKey, out var decoded) && decoded != null) return decoded;
            foreach (var kvp in decodedTextures)
            {
                if (kvp.Key.EndsWith(cleanKey, StringComparison.OrdinalIgnoreCase) || cleanKey.EndsWith(kvp.Key, StringComparison.OrdinalIgnoreCase))
                {
                    return kvp.Value;
                }
            }
            return null;
        }

        /// <summary>
        /// The GPU resource set of one decoded texture. Uploads are keyed by where the texture came from
        /// (<see cref="DecodedTexture.Source"/>: DAT and section, unique across the install), so every model or zone that
        /// loaded the same section shares one upload; a texture without a source gets its own. Never by name: texture
        /// names repeat across DATs with different pixels (1,009 names among the fixed NPC models alone), and a name key
        /// drew one model's face on another (Balasiel, #163).
        /// </summary>
        public ResourceSet GetOrCreateResourceSet(DecodedTexture texture)
        {
            ArgumentNullException.ThrowIfNull(texture);
            if (_byTexture.TryGetValue(texture, out var known)) return known;
            ResourceSet set;
            if (texture.Source.Length > 0 && _bySource.TryGetValue(texture.Source, out var shared))
            {
                set = shared.Set;
            }
            else
            {
                if (Upload(texture) is not { } uploaded) return _defaultResourceSet;
                if (texture.Source.Length > 0) _bySource[texture.Source] = uploaded;
                set = uploaded.Set;
            }
            _byTexture[texture] = set;
            return set;
        }

        private (Texture Tex, TextureView View, ResourceSet Set)? Upload(DecodedTexture decoded)
        {
            if (decoded.PixelsReleased)
            {
                // A resident zone's texture whose pixels went after its upload (#576), asked for after that upload was
                // evicted: drawn with the checkerboard rather than uploading nothing.
                if (_missing.TryAdd("released:" + decoded.Source, 0))
                {
                    GordianLog.Warn(LogCategories.GpuTex, $"Texture '{decoded.Name}' from '{decoded.Source}' was released after its upload and is no longer on the GPU.");
                }
                return null;
            }
            try
            {
                var factory = _gd.ResourceFactory;
                uint width = (uint)Math.Max(1, decoded.Width);
                uint height = (uint)Math.Max(1, decoded.Height);
                GordianLog.Debug(LogCategories.GpuTex, $"Uploading GPU texture '{decoded.Name}' from '{decoded.Source}', {width}x{height}.");
                // The mip chain is built by the loader off the render thread (#743); one built here is the fallback for a
                // texture made elsewhere, a CPU box filter (no GPU work, no submit).
                decoded.EnsureMipChain();
                var mips = decoded.MipLevels;
                uint levels = (uint)(1 + mips.Count);
                var tex = factory.CreateTexture(TextureDescription.Texture2D(width, height, levels, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
                _gd.UpdateTexture(tex, decoded.RgbaPixels, 0, 0, 0, width, height, 1, 0, 0);
                for (int level = 0; level < mips.Count; level++)
                {
                    var (mipWidth, mipHeight) = TextureMipChain.LevelSize((int)width, (int)height, level + 1);
                    _gd.UpdateTexture(tex, mips[level], 0, 0, 0, (uint)mipWidth, (uint)mipHeight, 1, (uint)(level + 1), 0);
                }
                var view = factory.CreateTextureView(tex);
                var set = factory.CreateResourceSet(new ResourceSetDescription(_textureLayout, view, _sampler));
                var entry = (tex, view, set);
                _uploads[set] = entry;
                return entry;
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Graphics, $"Failed to upload GPU texture '{decoded.Name}': {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// The resource set of the texture a submesh names in its own texture table (<see cref="Resolve"/>), uploaded
        /// as <see cref="GetOrCreateResourceSet(DecodedTexture)"/> keys it; the default checkerboard when the table has none.
        /// </summary>
        public ResourceSet GetOrCreateResourceSet(
            string? textureName,
            IReadOnlyDictionary<string, DecodedTexture>? decodedTextures)
        {
            if (string.IsNullOrWhiteSpace(textureName)) return _defaultResourceSet;
            if (Resolve(textureName, decodedTextures) is { } decoded) return GetOrCreateResourceSet(decoded);
            if (_missing.TryAdd(textureName.Trim(), 0)) GordianLog.Warn(LogCategories.GpuTex, $"TEXTURE NOT FOUND: '{textureName}', returning default checkerboard!");
            return _defaultResourceSet;
        }

        /// <summary>
        /// Retrieves or creates a GPU ResourceSet suitable for ocean/water rendering.
        /// Searches active zone textures for any texture identified as water/sea (e.g. 'sea01', 'water01', 'suimen');
        /// falls back to the procedural tileable ocean wave texture if none is present.
        /// </summary>
        public ResourceSet GetOrCreateWaterResourceSet(IReadOnlyDictionary<string, DecodedTexture>? activeTextures)
        {
            if (activeTextures != null)
            {
                // Priority 1: Full-color primary sea/water textures (umi, sea, quf, water, suimen)
                foreach (var kvp in activeTextures)
                {
                    string key = kvp.Key.ToLowerInvariant();
                    if (key.Contains("umi") || key.Contains("sea") || key.Contains("quf") || key.Contains("water") || key.Contains("suimen"))
                    {
                        var set = GetOrCreateResourceSet(kvp.Key, activeTextures);
                        if (set != _defaultResourceSet)
                        {
                            return set;
                        }
                    }
                }

                // Priority 2: Secondary wave, ripple, shoreline, or river textures
                foreach (var kvp in activeTextures)
                {
                    if (Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, kvp.Key))
                    {
                        var set = GetOrCreateResourceSet(kvp.Key, activeTextures);
                        if (set != _defaultResourceSet)
                        {
                            return set;
                        }
                    }
                }
            }

            return _defaultWaterResourceSet;
        }

        /// <summary>The number of textures uploaded and not evicted.</summary>
        public int UploadCount => _uploads.Count;

        /// <summary>
        /// Stops sharing the current uploads with textures decoded from now on (a VFS reload or <c>/reloaddats</c>, #374):
        /// a DAT read again has the same <see cref="DecodedTexture.Source"/> but may have new pixels, so its textures upload
        /// again instead of drawing the old upload. Textures already drawn keep their uploads until evicted. Nothing is
        /// uploaded here: the new textures upload as they are drawn or as their zone is built, like any other.
        /// </summary>
        public void ForgetSources() => _bySource.Clear();

        /// <summary>
        /// Frees the uploads of these textures (a zone leaving the GPU, #322), except uploads that
        /// <paramref name="keepTextures"/> (the textures of the zones still resident) draw with. Returns how many uploads
        /// were freed. Compared by upload, not by source: after <see cref="ForgetSources"/> one source can have an old
        /// upload (a stale zone) and a new one (the same zone read again). Call under the device lock: no frame may be
        /// recording with them.
        /// </summary>
        public int Evict(IEnumerable<DecodedTexture> textures, IEnumerable<DecodedTexture>? keepTextures = null)
        {
            ArgumentNullException.ThrowIfNull(textures);
            var keep = new HashSet<ResourceSet>(ReferenceEqualityComparer.Instance);
            if (keepTextures != null)
            {
                foreach (var texture in keepTextures)
                {
                    if (texture != null && UploadOf(texture) is { } set) keep.Add(set);
                }
            }

            var victims = new HashSet<ResourceSet>(ReferenceEqualityComparer.Instance);
            foreach (var texture in textures)
            {
                if (texture == null) continue;
                var set = UploadOf(texture);
                // The dropped texture is forgotten either way (its pixels are not kept alive by the cache).
                _byTexture.TryRemove(texture, out _);
                if (set == null || keep.Contains(set)) continue;
                victims.Add(set);
            }
            if (victims.Count == 0) return 0;
            // Other decoded instances of an evicted upload (a reread DAT) and its source entry point at the same set.
            foreach (var (texture, set) in _byTexture)
            {
                if (victims.Contains(set)) _byTexture.TryRemove(texture, out _);
            }
            foreach (var (source, entry) in _bySource)
            {
                if (victims.Contains(entry.Set)) _bySource.TryRemove(source, out _);
            }
            int freed = 0;
            foreach (var set in victims)
            {
                if (!_uploads.TryRemove(set, out var entry)) continue;
                entry.Set.Dispose();
                entry.View.Dispose();
                entry.Tex.Dispose();
                freed++;
            }
            return freed;
        }

        /// <summary>The number of decoded textures (and their pixels) the cache keeps alive.</summary>
        internal int TextureCount => _byTexture.Count;

        /// <summary>The number of uploads dropped by the last <see cref="RetainOnly"/> and not disposed yet.</summary>
        internal int RetiredCount => _retired.Count;

        /// <summary>
        /// Forgets every decoded texture not in <paramref name="inUse"/>, and drops the uploads none of those draws with
        /// (#1409: the textures of characters who left). A model built again decodes new instances of the same sources, so
        /// the old instances go even while their upload stays. The dropped uploads are disposed at the next call, so calls
        /// must be far enough apart that no frame in flight reads them then (the entity sweep's interval). Returns how many
        /// uploads were dropped. Call under the device lock.
        /// </summary>
        public int RetainOnly(IReadOnlySet<DecodedTexture> inUse)
        {
            ArgumentNullException.ThrowIfNull(inUse);
            DisposeRetired();

            var keep = new HashSet<ResourceSet>(ReferenceEqualityComparer.Instance);
            foreach (var texture in inUse)
            {
                if (UploadOf(texture) is { } set) keep.Add(set);
            }
            foreach (var (texture, _) in _byTexture)
            {
                if (!inUse.Contains(texture)) _byTexture.TryRemove(texture, out _);
            }
            foreach (var (source, entry) in _bySource)
            {
                if (!keep.Contains(entry.Set)) _bySource.TryRemove(source, out _);
            }
            foreach (var (set, _) in _uploads)
            {
                if (!keep.Contains(set) && _uploads.TryRemove(set, out var entry)) _retired.Add(entry);
            }
            return _retired.Count;
        }

        private void DisposeRetired()
        {
            foreach (var entry in _retired)
            {
                entry.Set.Dispose();
                entry.View.Dispose();
                entry.Tex.Dispose();
            }
            _retired.Clear();
        }

        /// <summary>The upload a texture draws with (its own, else its source's current one), or null when it has none.</summary>
        private ResourceSet? UploadOf(DecodedTexture texture)
        {
            if (_byTexture.TryGetValue(texture, out var set)) return set == _defaultResourceSet ? null : set;
            if (texture.Source.Length > 0 && _bySource.TryGetValue(texture.Source, out var shared)) return shared.Set;
            return null;
        }

        public void Clear()
        {
            DisposeRetired();
            foreach (var entry in _uploads.Values)
            {
                entry.Set.Dispose();
                entry.View.Dispose();
                entry.Tex.Dispose();
            }
            _uploads.Clear();
            _bySource.Clear();
            _byTexture.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Clear();

            _defaultWaterResourceSet.Dispose();
            _defaultWaterTextureView.Dispose();
            _defaultWaterTexture.Dispose();

            _neutralResourceSet.Dispose();
            _neutralTextureView.Dispose();
            _neutralTexture.Dispose();
            _defaultResourceSet.Dispose();
            _defaultTextureView.Dispose();
            _defaultTexture.Dispose();
            _sampler.Dispose();
        }
    }
}
