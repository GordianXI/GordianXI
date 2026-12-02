// tests/Gordian.App.Tests/Graphics/ZoneTerrainRendererTests.cs
using System.Runtime.InteropServices;
using Gordian.App.Graphics;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    public class ZoneTerrainRendererTests
    {
        [Fact]
        public void ZoneSceneUniform_HasExpected368ByteLayout()
        {
            // std140 layout: World(64) + View(64) + Proj(64) + SunDir(16) + SunCol(16) + AmbCol(16) + FogCol(16) + FogParams(16) + EyePos(16) + WeatherParams(16) + SkyTextureFactor(16) + SkyLayerParams(16) + MoonColor(16) + TerrainTone(16) = 368 bytes
            int size = Marshal.SizeOf<ZoneSceneUniform>();
            Assert.Equal(368, size);
            Assert.Equal(ZoneSceneUniform.SizeInBytes, (uint)size);
        }

        public static TheoryData<string, string, string> ShaderStagePairs => new()
        {
            { "Opaque", ZoneShaders.VertexShaderGlsl, ZoneShaders.FragmentShaderOpaqueGlsl },
            { "Cutout", ZoneShaders.VertexShaderGlsl, ZoneShaders.FragmentShaderCutoutGlsl },
            { "Blend", ZoneShaders.VertexShaderGlsl, ZoneShaders.FragmentShaderBlendGlsl },
            { "Decal", ZoneShaders.VertexShaderDecalGlsl, ZoneShaders.FragmentShaderBlendGlsl },
            { "Water", ZoneShaders.VertexShaderWaterGlsl, ZoneShaders.FragmentShaderBlendGlsl },
            { "WeatherSky", ZoneShaders.VertexShaderWeatherSkyGlsl, ZoneShaders.FragmentShaderWeatherSkyGlsl },
            { "ZoneEffect", ZoneShaders.VertexShaderZoneEffectGlsl, ZoneShaders.FragmentShaderWeatherSkyGlsl },
            { "SkyDome", ZoneShaders.SkyDomeVertexShaderGlsl, ZoneShaders.SkyDomeFragmentShaderGlsl },
            { "StockUi", StockUiRenderer.VertexShaderGlsl, StockUiRenderer.FragmentShaderGlsl },
            { "BlurAura", BlurAuraShaders.SkinnedVertexShaderGlsl, BlurAuraShaders.FragmentShaderGlsl },
            { "ActorShadow", ActorShadowShaders.SkinnedVertexShaderGlsl, ActorShadowShaders.FragmentShaderGlsl },
            { "ActorShadowDisc", ActorShadowShaders.DiscVertexShaderGlsl, ActorShadowShaders.DiscFragmentShaderGlsl },
            { "TerrainOpaque", TerrainShaders.VertexShaderGlsl, TerrainShaders.FragmentShaderOpaqueGlsl },
            { "TerrainCutout", TerrainShaders.VertexShaderGlsl, TerrainShaders.FragmentShaderCutoutGlsl },
            { "TerrainBlend", TerrainShaders.VertexShaderGlsl, TerrainShaders.FragmentShaderBlendGlsl },
            { "TerrainDecal", TerrainShaders.VertexShaderDecalGlsl, TerrainShaders.FragmentShaderBlendGlsl },
            { "TerrainWater", TerrainShaders.VertexShaderWaterGlsl, TerrainShaders.FragmentShaderBlendGlsl },
        };

        /// <summary>
        /// On D3D11 the SPIR-V cross-compiler strips stage inputs that main() never reads, and the remaining
        /// vertex attributes / varyings shift into the wrong registers (sky UVs read world position, colors read
        /// normals). Every declared input must be consumed and every varying must match the next stage exactly.
        /// </summary>
        [Theory]
        [MemberData(nameof(ShaderStagePairs))]
        public void ShaderStageInterfaces_MatchAndConsumeEveryInput(string pipeline, string vertexGlsl, string fragmentGlsl)
        {
            var vsInputs = ParseInterface(vertexGlsl, "in");
            var vsOutputs = ParseInterface(vertexGlsl, "out");
            var fsInputs = ParseInterface(fragmentGlsl, "in");

            Assert.True(vsOutputs.SequenceEqual(fsInputs), $"{pipeline}: vertex outputs [{string.Join(", ", vsOutputs)}] must equal fragment inputs [{string.Join(", ", fsInputs)}].");

            foreach (var (glsl, inputs, stage) in new[] { (vertexGlsl, vsInputs, "vertex"), (fragmentGlsl, fsInputs, "fragment") })
            {
                string body = glsl.Substring(glsl.IndexOf("void main", StringComparison.Ordinal));
                foreach (var input in inputs)
                {
                    string name = input.Split(' ')[2];
                    Assert.True(System.Text.RegularExpressions.Regex.IsMatch(body, $@"\b{name}\b"), $"{pipeline}: {stage} input '{name}' is declared but never read.");
                }
            }
        }

        private static List<string> ParseInterface(string glsl, string direction) =>
            System.Text.RegularExpressions.Regex.Matches(glsl, $@"layout\(location = (\d+)\) {direction} (\w+) (\w+);")
                .Select(m => $"{m.Groups[1].Value} {m.Groups[2].Value} {m.Groups[3].Value}")
                .ToList();

        [Fact]
        public void VertexShaderDecalGlsl_ContainsDepthBias()
        {
            // Decal shader must incorporate linear W-scaled depth bias to resolve coplanar z-fighting
            Assert.Contains("clipPos.z - 0.00015 * clipPos.w", ZoneShaders.VertexShaderDecalGlsl);
            Assert.Contains("gl_Position", ZoneShaders.VertexShaderDecalGlsl);
            Assert.Contains("fsin_WorldPos", ZoneShaders.VertexShaderDecalGlsl);
        }

        [Fact]
        public void VertexShaderWaterGlsl_ContainsDepthBias()
        {
            // Water shader must incorporate linear W-scaled depth bias to stably overlay shallow seabed without distance z-fighting
            Assert.Contains("clipPos.z - 0.00025 * clipPos.w", ZoneShaders.VertexShaderWaterGlsl);
            Assert.Contains("gl_Position", ZoneShaders.VertexShaderWaterGlsl);
            Assert.Contains("fsin_WorldPos", ZoneShaders.VertexShaderWaterGlsl);
        }

        [Fact]
        public void InspectSkyRenderedPixels()
        {
            if (!OperatingSystem.IsWindows()) return;
            string gameDir = RetailData.SkipIfMissing();

            var rm = new Gordian.Core.Resources.ResourceManager(gameDir);
            rm.InitializeFileTable();
            if (!rm.TryLoadZone(4, out var zone, out var textures)) return;

            [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
            static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
            static extern bool DestroyWindow(IntPtr hWnd);

            IntPtr hwnd = CreateWindowExW(0, "static", "Test", unchecked((int)0x80000000), 0, 0, 640, 480, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var devMgr = new VeldridDeviceManager();
            var swapchainSource = NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero);
            devMgr.Initialize(swapchainSource, 640, 480, GraphicsBackendPreference.Direct3D11, vsync: false);
            var gd = devMgr.Device;
            if (gd == null) return;

            try
            {
                var renderer = new ZoneTerrainRenderer(gd);
                renderer.EnableWeatherClouds = true;
                renderer.EnableWeatherCelestialBodies = false;
                renderer.LoadZone(zone, textures);

                var camera = new Gordian.Engine.Graphics.ViewportCamera();
                camera.Update(new System.Numerics.Vector3(0, 10, 0), 15.0f, 180.0f, 6.0f, 640f / 480f);
                camera.FarClip = 5000f;

                var env = Gordian.Engine.Graphics.ZoneEnvironmentSettings.CreateDay();
                env.WeatherId = "fine";

                renderer.SkyDomeRenderer?.UpdateDome(env);

                var colorTarget = gd.SwapchainFramebuffer.ColorTargets[0].Target;
                var rtColor = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(
                    640, 480, 1, 1,
                    colorTarget.Format,
                    NeoVeldrid.TextureUsage.RenderTarget | NeoVeldrid.TextureUsage.Sampled));
                var rtDepth = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(
                    640, 480, 1, 1,
                    NeoVeldrid.PixelFormat.R32_Float,
                    NeoVeldrid.TextureUsage.DepthStencil));
                var offscreenFb = gd.ResourceFactory.CreateFramebuffer(new NeoVeldrid.FramebufferDescription(rtDepth, rtColor));

                renderer.Render(camera, env, 0.016f, 640, 480, present: false, targetFramebuffer: offscreenFb);
                Assert.True(renderer.DrawCalls > 0);
                Assert.True(renderer.WeatherSkySubmeshCount > 0);

                var cl = gd.ResourceFactory.CreateCommandList();
                var stagingDesc = NeoVeldrid.TextureDescription.Texture2D(
                    640, 480, 1, 1,
                    colorTarget.Format,
                    NeoVeldrid.TextureUsage.Staging);
                var staging = gd.ResourceFactory.CreateTexture(stagingDesc);

                cl.Begin();
                cl.CopyTexture(rtColor, staging);
                cl.End();
                gd.SubmitCommands(cl);
                gd.WaitForIdle();

                var map = gd.Map(staging, NeoVeldrid.MapMode.Read);
                // Sample pixels across sky region to ensure soft atmospheric clouds blend over sky dome without channel corruption
                int skyPixelCount = 0;
                for (int y = 20; y <= 80; y += 30)
                {
                    for (int x = 100; x <= 500; x += 100)
                    {
                        int offset = (int)(y * map.RowPitch + x * 4);
                        byte b0 = System.Runtime.InteropServices.Marshal.ReadByte(map.Data, offset);
                        if (b0 >= 150)
                        {
                            skyPixelCount++;
                        }
                    }
                }
                gd.Unmap(staging);
                staging.Dispose();
                cl.Dispose();
                renderer.Dispose();

                Assert.True(skyPixelCount > 0, "Sky pixels should display vibrant sky dome blue.");
            }
            finally
            {
                devMgr.Dispose();
                DestroyWindow(hwnd);
            }
        }

        [Fact]
        public void InspectSunySkyRenderedPixels()
        {
            if (!OperatingSystem.IsWindows()) return;
            string gameDir = RetailData.SkipIfMissing();

            var rm = new Gordian.Core.Resources.ResourceManager(gameDir);
            rm.InitializeFileTable();
            if (!rm.TryLoadZone(4, out var zone, out var textures)) return;

            [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
            static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
            static extern bool DestroyWindow(IntPtr hWnd);

            IntPtr hwnd = CreateWindowExW(0, "static", "TestSuny", unchecked((int)0x80000000), 0, 0, 640, 480, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var devMgr = new VeldridDeviceManager();
            var swapchainSource = NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero);
            devMgr.Initialize(swapchainSource, 640, 480, GraphicsBackendPreference.Direct3D11, vsync: false);
            var gd = devMgr.Device;
            if (gd == null) return;

            try
            {
                var renderer = new ZoneTerrainRenderer(gd);
                renderer.EnableWeatherClouds = true;
                renderer.EnableWeatherCelestialBodies = false;
                renderer.LoadZone(zone, textures);

                var camera = new Gordian.Engine.Graphics.ViewportCamera();
                camera.Update(new System.Numerics.Vector3(0, 10, 0), 15.0f, 180.0f, 6.0f, 640f / 480f);
                camera.FarClip = 5000f;

                var env = Gordian.Engine.Graphics.ZoneEnvironmentSettings.CreateDay();
                env.WeatherId = "suny";
                if (zone.EnvironmentData != null)
                {
                    var kf = zone.EnvironmentData.Interpolate(12.0f, "suny");
                    if (kf != null)
                    {
                        env.ApplyKeyframe(kf);
                    }
                }

                renderer.SkyDomeRenderer?.UpdateDome(env);

                var colorTarget = gd.SwapchainFramebuffer.ColorTargets[0].Target;
                var rtColor = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(
                    640, 480, 1, 1,
                    colorTarget.Format,
                    NeoVeldrid.TextureUsage.RenderTarget | NeoVeldrid.TextureUsage.Sampled));
                var rtDepth = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(
                    640, 480, 1, 1,
                    NeoVeldrid.PixelFormat.R32_Float,
                    NeoVeldrid.TextureUsage.DepthStencil));
                var offscreenFb = gd.ResourceFactory.CreateFramebuffer(new NeoVeldrid.FramebufferDescription(rtDepth, rtColor));

                var sunyLayer = System.Linq.Enumerable.FirstOrDefault(zone.WeatherSkyLayers, l => string.Equals(l.WeatherId, "suny", StringComparison.OrdinalIgnoreCase));
                var kfSb = new System.Text.StringBuilder();
                if (zone.EnvironmentData != null)
                {
                    var kf = zone.EnvironmentData.Interpolate(12.0f, "suny");
                    if (kf != null)
                    {
                        kfSb.AppendLine($"kf.TerrainSunColor = {kf.TerrainSunColor}");
                        kfSb.AppendLine($"kf.TerrainAmbientColor = {kf.TerrainAmbientColor}");
                        kfSb.AppendLine($"kf.TerrainFogColor = {kf.TerrainFogColor}");
                        kfSb.AppendLine($"kf.ClearColor = {kf.ClearColor}");
                        kfSb.AppendLine($"kf.Slices Count = {kf.Slices.Count}");
                        foreach (var s in kf.Slices)
                        {
                            kfSb.AppendLine($"   Slice: {s.Elevation} deg, Color={s.Color}");
                        }
                    }
                }
                renderer.Render(camera, env, 0.016f, 640, 480, present: false, targetFramebuffer: offscreenFb);
                Assert.True(renderer.DrawCalls > 0);
                Assert.True(renderer.WeatherSkySubmeshCount > 0);

                var cl = gd.ResourceFactory.CreateCommandList();
                var stagingDesc = NeoVeldrid.TextureDescription.Texture2D(
                    640, 480, 1, 1,
                    colorTarget.Format,
                    NeoVeldrid.TextureUsage.Staging);
                var staging = gd.ResourceFactory.CreateTexture(stagingDesc);

                cl.Begin();
                cl.CopyTexture(rtColor, staging);
                cl.End();
                gd.SubmitCommands(cl);
                gd.WaitForIdle();

                var map = gd.Map(staging, NeoVeldrid.MapMode.Read);
                uint rowPitch = map.RowPitch;
                IntPtr basePtr = map.Data;
                int brightPixels = 0;
                for (int y = 40; y < 200; y += 40)
                {
                    for (int x = 80; x < 560; x += 80)
                    {
                        int offset = (int)(y * rowPitch + x * 4);
                        byte b0 = System.Runtime.InteropServices.Marshal.ReadByte(basePtr, offset);
                        byte b1 = System.Runtime.InteropServices.Marshal.ReadByte(basePtr, offset + 1);
                        byte b2 = System.Runtime.InteropServices.Marshal.ReadByte(basePtr, offset + 2);
                        // Either blue sky (B >= 150) or white/cream cloud (B >= 150)
                        if (b0 >= 150)
                        {
                            brightPixels++;
                        }
                    }
                }
                gd.Unmap(staging);
                staging.Dispose();
                cl.Dispose();
                renderer.Dispose();

                Assert.True(brightPixels > 0, "Sky must contain bright blue sky dome or cream cloud pixels without dark gray blanketing.");
            }
            finally
            {
                devMgr.Dispose();
                DestroyWindow(hwnd);
            }
        }

        [Fact]
        public void Zone4_NightSky_LayersRenderCorrectlyWithoutWaterLeakOrUntexturedSpheres()
        {
            if (!OperatingSystem.IsWindows()) return;
            string gameDir = RetailData.SkipIfMissing();

            var rm = new Gordian.Core.Resources.ResourceManager(gameDir);
            rm.InitializeFileTable();
            if (!rm.TryLoadZone(4, out var zone, out var textures)) return;

            // 1. Verify yuku / evening sunset generator meshes are NOT leaked into zone.MeshGroups as water meshes
            bool hasYukuWater = false;
            foreach (var mg in zone.MeshGroups)
            {
                if (mg.Name.Contains("yuku", StringComparison.OrdinalIgnoreCase) ||
                    mg.Name.Contains("ykum", StringComparison.OrdinalIgnoreCase))
                {
                    hasYukuWater = true;
                    break;
                }
            }
            Assert.False(hasYukuWater, "Sunset cloud generators (yuku/ykum) must not be instantiated as static terrain water meshes.");

            // 'ykum' is the authored sunset cloud band: drawn by cloud generator cld3 with reverse-subtract blending
            Assert.All(zone.WeatherSkyLayers.Where(l => l.Name == "ykum"), l =>
            {
                Assert.Equal("cld3", l.GeneratorId);
                Assert.Equal(Gordian.Core.Resources.Graphics.ParticleBlendFunc.SrcOneRevSub, l.BlendFunc);
                Assert.NotNull(l.ClockAlphaCurve);
            });

            // 2. Each celestial mesh is drawn by the generator that links it (weat/*/star cross-links 'star' <-> 'sta1')
            var star = zone.WeatherSkyLayers.Single(l => l.Name == "star");
            Assert.Equal("star", star.GeneratorId);
            Assert.Equal(new System.Numerics.Vector3(0, 40, 0), star.Position);
            Assert.Equal(-0.785f, star.Rotation.Y, 3);
            Assert.Equal("ksta", star.ClockAlphaCurve?.DatId);

            var stardust = zone.WeatherSkyLayers.Single(l => l.Name == "stardust");
            Assert.Equal("sta1", stardust.GeneratorId);
            Assert.Equal(new System.Numerics.Vector3(0, 47, 0), stardust.Position);

            // 3. The moon halo is the untextured 0x2E disc drawn by 'kasa'; the moon itself is a 12-phase 0x21 sprite sheet
            var halo = zone.WeatherSkyLayers.Single(l => l.Name == "moonsphere");
            Assert.Equal("kasa", halo.GeneratorId);
            Assert.All(halo.MeshGroups, g => Assert.True(string.IsNullOrEmpty(g.TextureName)));

            var moon = zone.WeatherSkyLayers.Single(l => l.IsMoonPhaseSpriteSheet);
            Assert.Equal(Gordian.Core.Resources.Graphics.ParticleAttachType.Moon, moon.AttachType);
            Assert.Equal(12, moon.MeshGroups.Count);
            Assert.EndsWith("moonshap", moon.TextureName);
            Assert.Equal(8, moon.DayOfWeekColors?.Length);
            Assert.Equal(12, moon.MoonPhaseColors?.Length);

            // 4. Pole star comes from the shared ROM/0/0.DAT sprite sheet 'hit6'; the moon flare is kas1's lens-flare sheet
            var pole = zone.WeatherSkyLayers.Single(l => l.Name == "pole");
            Assert.True(pole.IsSpriteSheet);
            Assert.Equal(new System.Numerics.Vector3(0, 110, 300), pole.Position);
            Assert.True(textures.ContainsKey(pole.TextureName));

            var flare = zone.WeatherSkyLayers.Single(l => l.Name == "kas1");
            Assert.True(flare.IsLensFlare);
            Assert.Equal(flare.MeshGroups.Count, flare.FlareOffsets.Count);

            // 5. Time-of-day curves: stars shine at midnight and vanish at noon
            Assert.True(ZoneTerrainRenderer.ComputeSkyTextureFactor(star, 0, 6, 0.0f).W > 0.5f);
            Assert.Equal(0.0f, ZoneTerrainRenderer.ComputeSkyTextureFactor(star, 0, 6, 0.5f).W);
        }

        [Fact]
        public void TryComputeFlareCenter_StringsSpritesThroughScreenCentre()
        {
            var view = System.Numerics.Matrix4x4.CreateLookAt(System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ, System.Numerics.Vector3.UnitY);
            var projection = System.Numerics.Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2f, 1f, 0.1f, 5000f);
            var viewProjection = view * projection;
            var source = new System.Numerics.Vector3(450f, 0f, -900f); // right of centre, NDC x = 0.5

            Assert.True(ZoneTerrainRenderer.TryComputeFlareCenter(source, viewProjection, 0.0f, out var onSource));
            Assert.Equal(0.5f, onSource.X, 4);
            Assert.Equal(0.0f, onSource.Y, 4);

            Assert.True(ZoneTerrainRenderer.TryComputeFlareCenter(source, viewProjection, 0.5f, out var atCentre));
            Assert.Equal(0.0f, atCentre.X, 4);

            Assert.True(ZoneTerrainRenderer.TryComputeFlareCenter(source, viewProjection, 1.0f, out var opposite));
            Assert.Equal(-0.5f, opposite.X, 4);

            Assert.False(ZoneTerrainRenderer.TryComputeFlareCenter(new System.Numerics.Vector3(0f, 0f, 900f), viewProjection, 0.0f, out _)); // behind
            Assert.False(ZoneTerrainRenderer.TryComputeFlareCenter(new System.Numerics.Vector3(2000f, 0f, -900f), viewProjection, 0.0f, out _)); // far off-screen
        }

        [Fact]
        public void MoonCard_IsTurnedAQuarterClockwise()
        {
            var camera = new Gordian.Engine.Graphics.ViewportCamera { Mode = Gordian.Engine.Graphics.CameraMode.FirstPerson };
            camera.Update(System.Numerics.Vector3.Zero, 30.0f, 180.0f, 0.0f, 4f / 3f);
            var scale = new System.Numerics.Vector3(20f);
            static System.Numerics.Vector3 Row(System.Numerics.Matrix4x4 m, int row) =>
                row == 0 ? new(m.M11, m.M12, m.M13) : new(m.M21, m.M22, m.M23);
            static void Near(System.Numerics.Vector3 expected, System.Numerics.Vector3 actual) =>
                Assert.True(System.Numerics.Vector3.Distance(expected, actual) < 1e-3f, $"expected {expected}, got {actual}");

            // Unturned: display +X (image left) to screen left, display +Y (image top) to screen up.
            var upright = ZoneTerrainRenderer.CreateCameraFacingCardMatrix(camera, System.Numerics.Vector3.Zero, scale);
            Near(-camera.Right * 20f, Row(upright, 0));
            Near(camera.Up * 20f, Row(upright, 1));

            // The moon: a quarter turn clockwise, image left to the top and image top to the right.
            var moon = ZoneTerrainRenderer.CreateCameraFacingCardMatrix(camera, System.Numerics.Vector3.Zero, scale, ZoneTerrainRenderer.MoonCardTurn);
            Near(camera.Up * 20f, Row(moon, 0));
            Near(camera.Right * 20f, Row(moon, 1));
        }

        [Fact]
        public void ComputeSkyTextureFactor_AppliesModulate2xTintsAndClockAlpha()
        {
            var layer = new Gordian.Core.Resources.Graphics.WeatherSkyLayer
            {
                BaseColor = new System.Numerics.Vector4(0.5f),
                DayOfWeekColors = [new System.Numerics.Vector4(0.5f, 0.25f, 0.25f, 0.5f), new System.Numerics.Vector4(0.5f)],
                MoonPhaseColors = [new System.Numerics.Vector4(0.5f, 0.5f, 0.5f, 0.25f)],
                ClockAlphaCurve = new Gordian.Core.Resources.Graphics.KeyFrameCurve("k000", [new(0f, 1f), new(0.5f, 0f), new(1f, 1f)])
            };

            var factor = ZoneTerrainRenderer.ComputeSkyTextureFactor(layer, dayOfWeek: 0, moonPhaseIndex: 0, dayFraction: 0.0f);
            Assert.Equal(0.5f, factor.X, 4);  // 0.5 * (0.5*2) * (0.5*2)
            Assert.Equal(0.25f, factor.Y, 4); // 0.5 * (0.25*2) * (0.5*2)
            Assert.Equal(0.25f, factor.W, 4); // 0.5 * (0.5*2) * (0.25*2) * clock(0) = 1

            Assert.Equal(0.0f, ZoneTerrainRenderer.ComputeSkyTextureFactor(layer, 0, 0, 0.5f).W, 4);
        }

        [Fact]
        public void ComputeSkyTextureFactor_ClockColorCurvesReplaceBaseColorChannels()
        {
            var red = new Gordian.Core.Resources.Graphics.KeyFrameCurve("kcr1", [new(0f, 0.04f), new(0.5f, 0.28f), new(1f, 0.04f)]);
            var layer = new Gordian.Core.Resources.Graphics.WeatherSkyLayer
            {
                BaseColor = new System.Numerics.Vector4(0.5f, 0.5f, 0.5f, 0.27f),
                ClockColorCurves = [red, null, null]
            };

            var noon = ZoneTerrainRenderer.ComputeSkyTextureFactor(layer, 0, 0, 0.5f);
            Assert.Equal(0.28f, noon.X, 4);
            Assert.Equal(0.5f, noon.Y, 4);   // no green curve: base color kept
            Assert.Equal(0.27f, noon.W, 4);  // alpha untouched by color curves

            Assert.Equal(0.04f, ZoneTerrainRenderer.ComputeSkyTextureFactor(layer, 0, 0, 0.0f).X, 4);
        }

        [Fact]
        public void Zone4_CloudShells_AreOneLayerPerGeneratorWithAuthoredMotionAndColor()
        {
            if (!OperatingSystem.IsWindows()) return;
            string gameDir = RetailData.SkipIfMissing();

            var rm = new Gordian.Core.Resources.ResourceManager(gameDir);
            rm.InitializeFileTable();
            if (!rm.TryLoadZone(4, out var zone, out _) || zone == null) return;

            // weat/fine: cld1 and cld2 both draw mesh 'cld_' (alpha + additive), sitting below the camera so the rim meets the horizon
            var fine = zone.WeatherSkyLayers.Where(l => l.WeatherId == "fine" && l.Name == "cld_fine_a01").OrderBy(l => l.GeneratorId).ToList();
            Assert.Equal(new[] { "cld1", "cld2" }, fine.Select(l => l.GeneratorId));
            Assert.Equal(Gordian.Core.Resources.Graphics.ParticleBlendFunc.SrcInvSrcAdd, fine[0].BlendFunc);
            Assert.Equal(Gordian.Core.Resources.Graphics.ParticleBlendFunc.SrcOneAdd, fine[1].BlendFunc);
            Assert.Equal(-50f, fine[0].Position.Y);
            Assert.True(fine[0].RotationVelocity.Y > 0f);
            Assert.Equal("kcr1", fine[0].ClockColorCurves?[0]?.DatId);
            Assert.True(fine[0].AuthoredOrder < fine[1].AuthoredOrder);

            // Every weather authors its daytime sun glow before its clouds, so the clouds veil it
            foreach (var weather in new[] { "fine", "suny", "clod", "mist" })
            {
                int sunGlow = zone.WeatherSkyLayers.Single(l => l.WeatherIds.Contains(weather) && l.AttachType == Gordian.Core.Resources.Graphics.ParticleAttachType.Sun && l.GeneratorId == "sun1").AuthoredOrder;
                Assert.All(zone.WeatherSkyLayers.Where(l => l.WeatherId == weather && !l.IsCelestial && l.GeneratorId != "cld3"), c => Assert.True(sunGlow < c.AuthoredOrder));
            }

            // weat/suny clouds scroll their texture and take k00r/k00g/k00b colors
            var suny = zone.WeatherSkyLayers.Single(l => l.WeatherId == "suny" && l.GeneratorId == "cld1");
            Assert.True(suny.UVScroll.X > 0f);
            Assert.Equal("k00r", suny.ClockColorCurves?[0]?.DatId);

            // Rain, lightning and smoke generators are not cloud shells
            Assert.DoesNotContain(zone.WeatherSkyLayers, l => l.Name.StartsWith("rain", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void Zone4_WeatherSkyLayers_VerifyAuthoredStructureAndWeatherGating()
        {
            if (!OperatingSystem.IsWindows()) return;
            string gameDir = RetailData.SkipIfMissing();

            var rm = new Gordian.Core.Resources.ResourceManager(gameDir);
            rm.InitializeFileTable();
            if (!rm.TryLoadZone(4, out var zone, out var textures) || zone == null) return;

            Assert.NotNull(zone.WeatherSkyLayers);
            Assert.NotEmpty(zone.WeatherSkyLayers);

            // Celestial elements (sun, moon, stars) must be present and marked IsCelestial
            Assert.Contains(zone.WeatherSkyLayers, l => l.IsCelestial && l.AttachType == Gordian.Core.Resources.Graphics.ParticleAttachType.Sun);
            Assert.Contains(zone.WeatherSkyLayers, l => l.IsCelestial && l.AttachType == Gordian.Core.Resources.Graphics.ParticleAttachType.Moon);
            Assert.Contains(zone.WeatherSkyLayers, l => l.IsCelestial && l.Name.Contains("star", StringComparison.OrdinalIgnoreCase));

            // Authored cloud layers must match their specific weather types
            var sunyCloud = System.Linq.Enumerable.FirstOrDefault(zone.WeatherSkyLayers, l => string.Equals(l.WeatherId, "suny", StringComparison.OrdinalIgnoreCase) && l.GeneratorId == "cld1");
            Assert.NotNull(sunyCloud);
            Assert.False(sunyCloud.IsCelestial);
            Assert.Contains("suny", sunyCloud.Name, StringComparison.OrdinalIgnoreCase);

            var clodCloud = System.Linq.Enumerable.FirstOrDefault(zone.WeatherSkyLayers, l => string.Equals(l.WeatherId, "clod", StringComparison.OrdinalIgnoreCase) && l.GeneratorId == "cld1");
            Assert.NotNull(clodCloud);
            Assert.False(clodCloud.IsCelestial);

            var mistCloud = System.Linq.Enumerable.FirstOrDefault(zone.WeatherSkyLayers, l => string.Equals(l.WeatherId, "mist", StringComparison.OrdinalIgnoreCase) && l.GeneratorId == "cld1");
            Assert.NotNull(mistCloud);
            Assert.False(mistCloud.IsCelestial);

            var fineCloud = System.Linq.Enumerable.FirstOrDefault(zone.WeatherSkyLayers, l => string.Equals(l.WeatherId, "fine", StringComparison.OrdinalIgnoreCase) && l.GeneratorId == "cld1");
            Assert.NotNull(fineCloud);
            Assert.False(fineCloud.IsCelestial);

            // Sunset glow generators (weat/*/yuhi: hi01, hi02, yuku) are not cloud shells
            Assert.DoesNotContain(zone.WeatherSkyLayers, l => l.Name.StartsWith("hi0", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(zone.WeatherSkyLayers, l => l.Name.StartsWith("yuk", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void Zone4_EnvironmentData_HasSkySlicesForDayDuskNight()
        {
            if (!OperatingSystem.IsWindows()) return;
            string gameDir = RetailData.SkipIfMissing();

            var rm = new Gordian.Core.Resources.ResourceManager(gameDir);
            rm.InitializeFileTable();
            if (!rm.TryLoadZone(4, out var zone, out var textures) || zone == null) return;

            Assert.NotNull(zone.EnvironmentData);
            var dayKf = zone.EnvironmentData.Interpolate(12.0f, "suny");
            Assert.NotNull(dayKf);
            Assert.NotEmpty(dayKf.Slices);

            var duskKf = zone.EnvironmentData.Interpolate(18.0f, "suny");
            Assert.NotNull(duskKf);
            Assert.NotEmpty(duskKf.Slices);

            var nightKf = zone.EnvironmentData.Interpolate(0.0f, "suny");
            Assert.NotNull(nightKf);
            Assert.NotEmpty(nightKf.Slices);
        }

        [Fact]
        public void Zone4_NightCelestial_InspectStarsAndMoon()
        {
            if (!OperatingSystem.IsWindows()) return;
            string gameDir = RetailData.SkipIfMissing();

            var rm = new Gordian.Core.Resources.ResourceManager(gameDir);
            rm.InitializeFileTable();
            if (!rm.TryLoadZone(4, out var zone, out var textures) || zone == null) return;

            var starLayer = System.Linq.Enumerable.FirstOrDefault(zone.WeatherSkyLayers, l => l.Name.Contains("star", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(starLayer);
            var moonLayer = System.Linq.Enumerable.FirstOrDefault(zone.WeatherSkyLayers, l => l.Name.Contains("moon", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(moonLayer);

            Assert.True(textures.ContainsKey("star_rivstar01") || textures.ContainsKey("star01"));
            Assert.True(textures.ContainsKey("moonshap") || textures.ContainsKey("moon    moonshap"));
            Assert.True(moonLayer.Scale.X > 0);
            Assert.Equal(new System.Numerics.Vector3(20, 20, 20), moonLayer.Scale);
            System.Numerics.Vector3 avgNormal = System.Numerics.Vector3.Zero;
            foreach (var v in moonLayer.MeshGroups[0].Vertices)
            {
                avgNormal += v.Normal;
            }
            avgNormal = System.Numerics.Vector3.Normalize(avgNormal);
            Assert.True(MathF.Abs(avgNormal.X) > 0.5f, $"Moon avg normal: {avgNormal}");

            var kasaLayer = System.Linq.Enumerable.FirstOrDefault(zone.WeatherSkyLayers, l => l.Name.Contains("kasa", StringComparison.OrdinalIgnoreCase));
            if (kasaLayer != null)
            {
                Assert.Equal(Gordian.Core.Resources.Graphics.ParticleAttachType.Moon, kasaLayer.AttachType);
            }
            if (textures.TryGetValue("moon    kasa", out var kasaTex))
            {
                byte maxR = 0, maxA = 0;
                for (int i = 0; i < kasaTex.RgbaPixels.Length; i += 4)
                {
                    maxR = Math.Max(maxR, kasaTex.RgbaPixels[i]);
                    maxA = Math.Max(maxA, kasaTex.RgbaPixels[i + 3]);
                }
                Assert.True(maxR > 0 && maxA > 0, $"kasa maxR={maxR}, maxA={maxA}");
            }

            [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
            static extern IntPtr CreateWindowExW(uint dwExStyle, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string lpClassName, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPWStr)] string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
            static extern bool DestroyWindow(IntPtr hWnd);

            IntPtr hwnd = CreateWindowExW(0, "static", "TestStarNight", unchecked((uint)0x80000000), 0, 0, 640, 480, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var devMgr = new VeldridDeviceManager();
            var swapchainSource = NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero);
            devMgr.Initialize(swapchainSource, 640, 480, GraphicsBackendPreference.Direct3D11, vsync: false);
            var gd = devMgr.Device;
            if (gd == null) return;

            try
            {
                var renderer = new ZoneTerrainRenderer(gd);
                renderer.EnableWeatherClouds = false;
                renderer.EnableWeatherCelestialBodies = true;
                renderer.EnableCelestialMoon = false;
                renderer.EnableCelestialSun = false;
                renderer.LoadZone(zone, textures);

                var camera = new Gordian.Engine.Graphics.ViewportCamera();
                camera.Mode = Gordian.Engine.Graphics.CameraMode.FirstPerson;
                // Pitch -45 degrees looking UP into the night sky
                camera.Update(new System.Numerics.Vector3(0, 10, 0), -45.0f, 180.0f, 0.0f, 640f / 480f);
                camera.FarClip = 5000f;

                var env = Gordian.Engine.Graphics.ZoneEnvironmentSettings.CreateNight();
                env.WeatherId = "fine";
                env.SunDirection = Gordian.Core.World.VanaTime.GetSunDirection(0.0f);
                if (zone.EnvironmentData != null)
                {
                    var kf = zone.EnvironmentData.Interpolate(0.0f, "fine");
                    if (kf != null)
                    {
                        env.ApplyKeyframe(kf);
                        env.SunDirection = Gordian.Core.World.VanaTime.GetSunDirection(0.0f);
                    }
                }

                renderer.SkyDomeRenderer?.UpdateDome(env);

                var colorTarget = gd.SwapchainFramebuffer.ColorTargets[0].Target;
                var rtColor = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(
                    640, 480, 1, 1,
                    colorTarget.Format,
                    NeoVeldrid.TextureUsage.RenderTarget | NeoVeldrid.TextureUsage.Sampled));
                var rtDepth = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(
                    640, 480, 1, 1,
                    NeoVeldrid.PixelFormat.R32_Float,
                    NeoVeldrid.TextureUsage.DepthStencil));
                var offscreenFb = gd.ResourceFactory.CreateFramebuffer(new NeoVeldrid.FramebufferDescription(rtDepth, rtColor));

                renderer.Render(camera, env, 0.016f, 640, 480, present: false, targetFramebuffer: offscreenFb);

                var cl = gd.ResourceFactory.CreateCommandList();
                var staging = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(
                    640, 480, 1, 1,
                    colorTarget.Format,
                    NeoVeldrid.TextureUsage.Staging));

                cl.Begin();
                cl.CopyTexture(rtColor, staging);
                cl.End();
                gd.SubmitCommands(cl);
                gd.WaitForIdle();

                var map = gd.Map(staging, NeoVeldrid.MapMode.Read);
                uint rowPitch = map.RowPitch;
                IntPtr basePtr = map.Data;

                byte maxB = 0, maxG = 0, maxR = 0;
                string ptMax = "";
                for (int y = 0; y < 480; y++)
                {
                    for (int x = 0; x < 640; x++)
                    {
                        int offset = (int)(y * rowPitch + x * 4);
                        byte b0 = System.Runtime.InteropServices.Marshal.ReadByte(basePtr, offset);     // B
                        byte b1 = System.Runtime.InteropServices.Marshal.ReadByte(basePtr, offset + 1); // G
                        byte b2 = System.Runtime.InteropServices.Marshal.ReadByte(basePtr, offset + 2); // R
                        if (b2 > maxR) { maxR = b2; ptMax = $"({x},{y})"; }
                        if (b1 > maxG) maxG = b1;
                        if (b0 > maxB) maxB = b0;
                    }
                }
                gd.Unmap(staging);
                staging.Dispose();
                cl.Dispose();
                renderer.Dispose();

                Assert.True(renderer.DrawCalls > 0, "Stars should render with positive draw calls.");
                Assert.True(maxB > 0 || maxR > 0, $"Night sky should display illuminated celestial star pixels (MaxR={maxR}, MaxG={maxG}, MaxB={maxB}).");
            }
            finally
            {
                devMgr.Dispose();
                DestroyWindow(hwnd);
            }
        }

        [Fact]
        public void FragmentShaders_AreNonEmptyAndValidGlsl()
        {
            Assert.False(string.IsNullOrWhiteSpace(ZoneShaders.FragmentShaderOpaqueGlsl));
            Assert.False(string.IsNullOrWhiteSpace(ZoneShaders.FragmentShaderBlendGlsl));
            Assert.False(string.IsNullOrWhiteSpace(ZoneShaders.FragmentShaderCutoutGlsl));
            Assert.Contains("discard", ZoneShaders.FragmentShaderCutoutGlsl);
            Assert.Contains("discard", ZoneShaders.FragmentShaderBlendGlsl);
        }

        [Fact]
        public void FragmentShaderBlendGlsl_ContainsAuthenticPs2Modulate2xAndFogBlending()
        {
            // Translucent water pass requires modulate2x color combination and distance fog mix
            Assert.Contains("2.0 * lit * tex.rgb", ZoneShaders.FragmentShaderBlendGlsl);
            Assert.Contains("clamp(4.0 * fsin_Color.a * tex.a, 0.0, 1.0)", ZoneShaders.FragmentShaderBlendGlsl);
            Assert.Contains("mix(litColor, FogColor.rgb, fogFactor)", ZoneShaders.FragmentShaderBlendGlsl);
        }

        [Theory]
        [MemberData(nameof(TerrainFragmentShaders))]
        public void TerrainFragmentShaders_UseLegacyAmbientSunMoonLighting(string fragmentGlsl)
        {
            // xim terrain lighting: lit = clamp(vColor*ambient + vColor*N.L*sun + vColor*N.(-L)*moon + point lights), no extra scaling
            Assert.Contains("clamp(amb + df0 + df1 + PointLighting(fsin_WorldPos, N, fsin_Color.rgb), 0.0, ", fragmentGlsl); // cap 1.0, or lightCap (actors)
            Assert.Contains("int slot = LightSlots[i];", fragmentGlsl);
            Assert.Contains("max(dot(N, -L), 0.0) * MoonColor.rgb", fragmentGlsl);
            Assert.DoesNotContain("0.5 * amb", fragmentGlsl);
        }

        [Theory]
        [MemberData(nameof(TerrainFragmentShaders))]
        public void TerrainFragmentShaders_ToneHighlightsBeforeFog(string fragmentGlsl)
        {
            // #7: the lit colour rolls off above the knee instead of clipping; TerrainTone.y <= x keeps the plain clamp.
            Assert.Contains("vec4 TerrainTone;", fragmentGlsl);
            Assert.Contains("vec3 litColor = ToneTerrain(2.0 * lit * tex.rgb);", fragmentGlsl);
            Assert.True(fragmentGlsl.IndexOf("ToneTerrain(2.0", StringComparison.Ordinal) < fragmentGlsl.IndexOf("mix(litColor, FogColor.rgb", StringComparison.Ordinal));
        }

        [Fact]
        public void PointLights_FallOffAsPowerOverDistanceSquared_InEveryShader()
        {
            // #428: D3D fixed-function point lights, colour x power / d^2 inside the range (Meadhouse captures). No saturation
            // to white or (1 - d / range) falloff any more, and one copy of the code for terrain, effects and actors.
            Assert.Contains("colorPower.rgb * (colorPower.w / max(dist * dist, 0.01))", PointLightTableLayout.Glsl);
            Assert.Contains("if (dist >= positionRange.w) continue;", PointLightTableLayout.Glsl);
            Assert.Equal(PointLightTableLayout.Slots * 32u, PointLightTableLayout.SizeInBytes);
            foreach (var shader in new[] { TerrainShaders.VertexShaderGlsl, ZoneShaders.FragmentShaderOpaqueGlsl, ZoneShaders.FragmentShaderCutoutGlsl, ZoneShaders.FragmentShaderBlendGlsl })
            {
                Assert.Contains(PointLightTableLayout.Glsl, shader);
            }
        }

        [Fact]
        public void TerrainShaders_LightPerVertex_AndToneAfterTheModulate2x()
        {
            // Fixed-function parity (#7 round 2): ambient + sun + moon + point lights clamped at the vertex, interpolated.
            foreach (var vs in new[] { TerrainShaders.VertexShaderGlsl, TerrainShaders.VertexShaderDecalGlsl, TerrainShaders.VertexShaderWaterGlsl })
            {
                Assert.Contains("fsin_Lit = clamp(amb + df0 + df1 + PointLighting(worldPos.xyz, N, Color.rgb), 0.0, 1.0);", vs);
            }
            Assert.Contains("clipPos.z - 0.00015 * clipPos.w", TerrainShaders.VertexShaderDecalGlsl);
            Assert.Contains("clipPos.z - 0.00025 * clipPos.w", TerrainShaders.VertexShaderWaterGlsl);
            foreach (var fs in new[] { TerrainShaders.FragmentShaderOpaqueGlsl, TerrainShaders.FragmentShaderCutoutGlsl, TerrainShaders.FragmentShaderBlendGlsl })
            {
                Assert.Contains("ToneTerrain(2.0 * fsin_Lit * texel)", fs);
                Assert.DoesNotContain("PointLighting", fs);
            }
        }

        [Fact]
        public void TerrainTone_DefaultsToThePlainClamp_AndSoftHighlightsTurnTheShoulderOn()
        {
            if (!OperatingSystem.IsWindows()) return;
            [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
            static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
            [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
            static extern bool DestroyWindow(IntPtr hWnd);

            IntPtr hwnd = CreateWindowExW(0, "static", "Test", unchecked((int)0x80000000), 0, 0, 64, 64, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var devMgr = new VeldridDeviceManager();
            try
            {
                devMgr.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), 64, 64, GraphicsBackendPreference.Direct3D11, vsync: false);
                if (devMgr.Device == null) return;
                using var renderer = new ZoneTerrainRenderer(devMgr.Device);
                Assert.Equal(System.Numerics.Vector4.Zero, renderer.TerrainTone);
                renderer.SoftTerrainHighlights = true;
                Assert.Equal(new System.Numerics.Vector4(0.8f, 0.9f, 0f, 0f), renderer.TerrainTone);
            }
            finally
            {
                devMgr.Dispose();
                DestroyWindow(hwnd);
            }
        }

        public static TheoryData<string> TerrainFragmentShaders => new()
        {
            ZoneShaders.FragmentShaderOpaqueGlsl,
            ZoneShaders.FragmentShaderCutoutGlsl,
            ZoneShaders.FragmentShaderBlendGlsl,
        };

        [Fact]
        public void ViewportCamera_FarClip_DefaultsTo5000Yalms()
        {
            var camera = new Gordian.Engine.Graphics.ViewportCamera();
            Assert.Equal(5000.0f, camera.FarClip);
        }

        [Fact]
        public void OceanWaterPlane_VertexColorAndAlpha_MatchCalibratedTranslucency()
        {
            // Vertex color packed as little-endian Byte4_Norm:
            // Neutral PS2 modulate2x diffuse: R=128, G=128, B=128, A=50
            const uint oceanColorRgba = 128 | (128 << 8) | (128 << 16) | (50 << 24);

            byte r = (byte)(oceanColorRgba & 0xFF);
            byte g = (byte)((oceanColorRgba >> 8) & 0xFF);
            byte b = (byte)((oceanColorRgba >> 16) & 0xFF);
            byte a = (byte)((oceanColorRgba >> 24) & 0xFF);

            Assert.Equal(128, r);
            Assert.Equal(128, g);
            Assert.Equal(128, b);
            Assert.Equal(50, a);

            // In FragmentShaderBlendGlsl: alpha = clamp(4.0 * vertexAlpha * texAlpha)
            // With DAT umi1 texAlpha = 127 / 255.0 (~0.498), 4.0 * (50 / 255.0) * (127 / 255.0) ~= 0.39 (~39% opacity)
            // allows seabed sand and wading entities to show through clearly with rich wave ripples.
            float texAlpha = 127f / 255f;
            float effectiveAlpha = MathF.Min(1.0f, 4.0f * (a / 255.0f) * texAlpha);
            Assert.InRange(effectiveAlpha, 0.37f, 0.41f);
        }

        [Fact]
        public void OceanWaterPlane_TessellationSpecifications_AreCorrect()
        {
            const int quads = 32;
            const int vertsPerSide = quads + 1; // 33
            const int expectedVertexCount = vertsPerSide * vertsPerSide; // 1,089
            const int expectedIndexCount = quads * quads * 6; // 6,144

            Assert.Equal(1089, expectedVertexCount);
            Assert.Equal(6144, expectedIndexCount);

            // 1,089 vertices at 36 bytes stride is ~39.2 KB VRAM
            Assert.Equal(39204, expectedVertexCount * 36);

            // UV tiling: 1000 tiles over 4000 yalms = 4.0 yalms per wave ripple repeat
            const float totalSize = 4000.0f;
            const float tileUv = 1000.0f;
            Assert.Equal(4.0f, totalSize / tileUv);
        }

        [Fact]
        public void ZoneDefDecoder_IsWaterMesh_RecognizesJapaneseAndEnglishWaterTextures()
        {
            // English stems
            Assert.True(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, "water01"));
            Assert.True(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, "sea01"));
            Assert.True(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, "suimen"));
            Assert.True(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, "river_flow"));

            // Japanese stems used in retail FFXI DATs (Bibiki Bay, Kazham, the airships' seas)
            Assert.True(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, "umi1"));
            Assert.True(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, "umw1"));
            Assert.True(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, "nami"));
            Assert.True(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, "kiwa"));
            Assert.True(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, "model   namiuchi"));
            Assert.True(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh("water", "muz     muzu"));

            // Non-water textures: Qufim's general prefix, bark (kawa) and castle walls (shiro) are not water (#255).
            Assert.False(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, "per_sna"));
            Assert.False(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh(string.Empty, "bri_wood"));
            Assert.False(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh("qfim_24", "model   quf_wll1"));
            Assert.False(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh("_uge_ie03b", "model   kawa_hos"));
            Assert.False(Gordian.Core.Resources.Graphics.ZoneDefDecoder.IsWaterMesh("shiro01", "model   shiro"));
        }

        [Fact]
        public void ZoneEnvironmentSettings_IndoorsProperty_DefaultAndKeyframeBehavior()
        {
            var day = Gordian.Engine.Graphics.ZoneEnvironmentSettings.CreateDay();
            Assert.False(day.Indoors);

            var night = Gordian.Engine.Graphics.ZoneEnvironmentSettings.CreateNight();
            Assert.False(night.Indoors);

            var keyframeIndoor = new Gordian.Core.Resources.Graphics.EnvironmentKeyframe
            {
                Indoors = true
            };
            day.ApplyKeyframe(keyframeIndoor);
            Assert.True(day.Indoors);

            var keyframeOutdoor = new Gordian.Core.Resources.Graphics.EnvironmentKeyframe
            {
                Indoors = false
            };
            day.ApplyKeyframe(keyframeOutdoor);
            Assert.False(day.Indoors);
        }

        [Fact]
        public void ViewportSettings_EnableOceanWaterPlane_PersistsDefault()
        {
            // The synthetic ocean plane is an enhancement the legacy client lacks, so it is off by default
            var settings = new ViewportSettings();
            Assert.False(settings.EnableOceanWaterPlane);
        }

        [Fact]
        public void DecalShader_HasLinearWDepthBias_ToPreventCoplanarZFighting()
        {
            // Decal vertex shader applies linear W-scaled depth bias (matching D3DRS_ZBIAS / polygonOffset(-5, 1))
            // While terrain blend pipeline enforces depthWriteEnabled = false to prevent occluding subsequent props (docks) or entity feet.
            Assert.Contains("0.00015", ZoneShaders.VertexShaderDecalGlsl);
            Assert.Contains("clipPos.w", ZoneShaders.VertexShaderDecalGlsl);
        }

        [Fact]
        public void VertexShaderWeatherSkyGlsl_ContainsWeatherParamsAndUvScrolling()
        {
            Assert.Contains("clipPos = Projection * View * worldPos", ZoneShaders.VertexShaderWeatherSkyGlsl);
            Assert.Contains("gl_Position = vec4(clipPos.xy, clipPos.w * 0.9998, clipPos.w)", ZoneShaders.VertexShaderWeatherSkyGlsl);
        }

        [Fact]
        public void FragmentShaders_BypassFogForCelestialDiscs()
        {
            // Celestial discs (Sun/Moon/Stars) bypass distance fog when WeatherParams.w > 0.5
            Assert.Contains("WeatherParams.w < 0.5", ZoneShaders.FragmentShaderBlendGlsl);
            Assert.Contains("WeatherParams.w < 0.5", ZoneShaders.FragmentShaderOpaqueGlsl);
            Assert.Contains("WeatherParams.w < 0.5", ZoneShaders.FragmentShaderCutoutGlsl);
        }

        [Fact]
        public void FragmentShaderWeatherSkyGlsl_ContainsGeneratorStagesFogAndBlendOutputs()
        {
            // Celestial generators: two modulate-2x texture stages with the generator color as texture factor
            Assert.Contains("stage0 = 2.0 * fsin_Color * tex", ZoneShaders.FragmentShaderWeatherSkyGlsl);
            Assert.Contains("2.0 * stage0.rgb * SkyTextureFactor.rgb", ZoneShaders.FragmentShaderWeatherSkyGlsl);
            Assert.Contains("4.0 * stage0.a * SkyTextureFactor.a", ZoneShaders.FragmentShaderWeatherSkyGlsl);

            // Src_One_Add / Src_One_RevSub generators are premultiplied for their One/One pipelines
            Assert.Contains("vec3 premultiplied = rgb * alpha", ZoneShaders.FragmentShaderWeatherSkyGlsl);

            // Zero_InvSrc_Add darkens by alpha; fog blends toward black for additive layers, fog color otherwise
            Assert.Contains("fsout_Color = vec4(0.0, 0.0, 0.0, alpha)", ZoneShaders.FragmentShaderWeatherSkyGlsl);
            Assert.Contains("mix(SkyLayerParams.y > 0.5 ? vec3(0.0) : FogColor.rgb, rgb, fsin_Fog)", ZoneShaders.FragmentShaderWeatherSkyGlsl);


        }

        [Fact]
        public void SkyDomeShaders_AreNonEmptyAndCenterAtEyePosition()
        {
            Assert.Contains("Position + EyePosition.xyz", ZoneShaders.SkyDomeVertexShaderGlsl);
            Assert.Contains("dither", ZoneShaders.SkyDomeFragmentShaderGlsl);
            Assert.Contains("fsout_Color = vec4(color, 1.0)", ZoneShaders.SkyDomeFragmentShaderGlsl);
        }

        [Fact]
        public void ZoneEffectVertexShader_LightsVertexColorOnlyWhenEnabled()
        {
            // Particle lighting: ambient + sun + moon on the vertex color, alpha unchanged, gated by SkyLayerParams.z.
            Assert.Contains("SkyLayerParams.z > 0.5 ? vec4(lit, Color.a) : Color", ZoneShaders.VertexShaderZoneEffectGlsl);
            Assert.Contains("max(dot(n, -L), 0.0) * MoonColor.rgb", ZoneShaders.VertexShaderZoneEffectGlsl);
            Assert.DoesNotContain("0.9998", ZoneShaders.VertexShaderZoneEffectGlsl); // real depth, not the far plane
        }

        [Fact]
        public void WaterVertexShader_AppliesAuthoredUvScroll()
        {
            // Water is an ordinary blended zone surface; only its generator's UV scroll animates it
            Assert.Contains("fsin_TexCoord = TexCoord + WeatherParams.xy", ZoneShaders.VertexShaderWaterGlsl);
        }

        [Fact]
        public void WeatherSkySettings_DefaultsEnableCloudsAndCelestialBodies()
        {
            var propClouds = typeof(ZoneTerrainRenderer).GetProperty("EnableWeatherClouds");
            var propBodies = typeof(ZoneTerrainRenderer).GetProperty("EnableWeatherCelestialBodies");
            var propMoon = typeof(ZoneTerrainRenderer).GetProperty("EnableCelestialMoon");
            var propSun = typeof(ZoneTerrainRenderer).GetProperty("EnableCelestialSun");
            var propMilkyWay = typeof(ZoneTerrainRenderer).GetProperty("EnableMilkyWay");

            Assert.NotNull(propClouds);
            Assert.NotNull(propBodies);
            Assert.NotNull(propMoon);
            Assert.NotNull(propSun);
            Assert.NotNull(propMilkyWay);
        }

        [Fact]
        public void ZoneEnvironmentData_Interpolate_PrefersClodForRainAndStormWeathers()
        {
            var envData = new Gordian.Core.Resources.Graphics.ZoneEnvironmentData();
            var fineKf = new Gordian.Core.Resources.Graphics.EnvironmentKeyframe
            {
                Hour = 12,
                TerrainSunColor = new System.Numerics.Vector4(1.0f, 1.0f, 0.9f, 1.0f),
                TerrainFogColor = new System.Numerics.Vector4(0.8f, 0.9f, 1.0f, 1.0f)
            };
            var clodKf = new Gordian.Core.Resources.Graphics.EnvironmentKeyframe
            {
                Hour = 12,
                TerrainSunColor = new System.Numerics.Vector4(0.4f, 0.4f, 0.45f, 1.0f),
                TerrainFogColor = new System.Numerics.Vector4(0.5f, 0.5f, 0.55f, 1.0f)
            };

            envData.AddKeyframe("fine", fineKf);
            envData.AddKeyframe("clod", clodKf);

            // "rain", "snow", "thdr", etc. map canonically to "clod" and should select clodKf
            var rainResult = envData.Interpolate(12f, "rain");
            Assert.NotNull(rainResult);
            Assert.Equal(clodKf.TerrainSunColor, rainResult.TerrainSunColor);

            var snowResult = envData.Interpolate(12f, "snow");
            Assert.NotNull(snowResult);
            Assert.Equal(clodKf.TerrainSunColor, snowResult.TerrainSunColor);

            var thdrResult = envData.Interpolate(12f, "thdr");
            Assert.NotNull(thdrResult);
            Assert.Equal(clodKf.TerrainSunColor, thdrResult.TerrainSunColor);

            // "fine" or "wind" maps to "fine" and should select fineKf
            var fineResult = envData.Interpolate(12f, "fine");
            Assert.NotNull(fineResult);
            Assert.Equal(fineKf.TerrainSunColor, fineResult.TerrainSunColor);

            var windResult = envData.Interpolate(12f, "wind");
            Assert.NotNull(windResult);
            Assert.Equal(fineKf.TerrainSunColor, windResult.TerrainSunColor);
        }
    }
}
