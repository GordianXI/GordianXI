// src/Gordian.App/Graphics/ActorShadowShaders.cs
namespace Gordian.App.Graphics
{
    /// <summary>
    /// SPIR-V cross-compiled shaders (D3D11 and Vulkan) for actor shadows: the skinned body flattened onto the ground plane
    /// under the actor along the light (silhouette), or a soft disc at the feet (blob). Both write only the colour target's
    /// alpha or multiply by it (see <c>EntityRenderer.Shadow.cs</c>), so their colour output is black. Every input and
    /// varying is consumed (D3D11 stage interface).
    /// Scene uniform use: SunDirection.xyz = direction toward the light (display space), SunDirection.w = the feet's height;
    /// WeatherParams.x = shadow opacity, .y = the pull toward the eye (yalms), .z = the pass (1 mask: output alpha = light
    /// left; 2 unmask: the caster's own body, unflattened, writing alpha 1 where it is the nearest surface; the reset and
    /// apply passes are one full-screen triangle each since #736);
    /// SkyTextureFactor = the ground plane the shadow lies on (display space): .xyz its up-facing unit normal, .w its
    /// offset (dot(normal, p) = w on the plane).
    /// </summary>
    public static class ActorShadowShaders
    {
        private const string SceneUniforms = @"
layout(set = 0, binding = 0) uniform ZoneSceneUniforms
{
    mat4 World;
    mat4 View;
    mat4 Projection;
    vec4 SunDirection;
    vec4 SunColor;
    vec4 AmbientColor;
    vec4 FogColor;
    vec4 FogParams;
    vec4 EyePosition;
    vec4 WeatherParams;
    vec4 SkyTextureFactor;
};
";

        // Pulled toward the eye so the flat shadow stays over ground that bulges above the plane it lies on; a wall thicker
        // than the pull still hides it.
        private const string PullTowardEye = @"
vec4 PullTowardEye(vec3 worldPos, float pull)
{
    vec3 toEye = EyePosition.xyz - worldPos;
    float eyeDistance = length(toEye);
    worldPos += toEye / max(eyeDistance, 1e-4) * min(pull, 0.5 * eyeDistance);
    return Projection * View * vec4(worldPos, 1.0);
}
";

        public const string SkinnedVertexShaderGlsl = @"#version 450

layout(location = 0) in vec3 Position0;
layout(location = 1) in vec3 Position1;
layout(location = 2) in vec3 Normal0;
layout(location = 3) in vec3 Normal1;
layout(location = 4) in vec2 Weights;
layout(location = 5) in vec2 Joints;
layout(location = 6) in vec2 TexCoord;
layout(location = 7) in vec4 Color;

layout(location = 0) out vec2 fsin_TexCoord;
layout(location = 1) out float fsin_Opacity;
layout(location = 2) out float fsin_VertexAlpha;
" + SceneUniforms + PullTowardEye + @"
#define MAX_JOINTS 200
layout(set = 2, binding = 0) uniform JointPalette
{
    vec4 uRot[MAX_JOINTS];
    vec4 uTrans[MAX_JOINTS];
    vec4 uScale[MAX_JOINTS];
};

vec3 qrot(vec4 q, vec3 v)
{
    return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v);
}

void main()
{
    int j0 = clamp(int(Joints.x), 0, MAX_JOINTS - 1);
    int j1Raw = int(Joints.y);
    int j1 = clamp(j1Raw, 0, MAX_JOINTS - 1);

    vec3 p0 = qrot(uRot[j0], uScale[j0].xyz * Position0);
    vec3 localPos;
    if (j1Raw < 0)
    {
        localPos = uTrans[j0].xyz + p0;
    }
    else
    {
        vec3 p1 = qrot(uRot[j1], uScale[j1].xyz * Position1);
        localPos = p0 + (Weights.x * uTrans[j0].xyz) + p1 + (Weights.y * uTrans[j1].xyz);
    }
    // Normals and the vertex colour do not shape a shadow; they are read so the cross-compiler keeps every attribute.
    float keep = step(-1e30, Normal0.x + Normal1.x + Color.a);

    vec4 worldPos = World * vec4(localPos, 1.0);
    fsin_TexCoord = TexCoord;
    fsin_Opacity = WeatherParams.x * keep;
    fsin_VertexAlpha = Color.a;
    if (WeatherParams.z > 1.5)
    {
        // Unmask: the caster's body where the actor shader drew it, nudged WeatherParams.y toward the eye so it passes
        // the depth test against itself (and only itself).
        gl_Position = PullTowardEye(worldPos.xyz, WeatherParams.y);
        return;
    }
    // Flatten onto the ground plane along the light: p - L * (distance above the plane / cos(L, normal)), the cosine kept
    // from vanishing on ground tilted away from the light; anything below the plane is lifted onto it.
    vec3 L = SunDirection.xyz;
    vec3 n = SkyTextureFactor.xyz;
    float above = max(dot(n, worldPos.xyz) - SkyTextureFactor.w, 0.0);
    worldPos.xyz -= L * (above / max(dot(n, L), 0.35));
    worldPos.xyz -= n * (dot(n, worldPos.xyz) - SkyTextureFactor.w);
    gl_Position = PullTowardEye(worldPos.xyz, WeatherParams.y);
}
";

        public const string FragmentShaderGlsl = @"#version 450

layout(location = 0) in vec2 fsin_TexCoord;
layout(location = 1) in float fsin_Opacity;
layout(location = 2) in float fsin_VertexAlpha;

layout(location = 0) out vec4 fsout_Color;
" + SceneUniforms + @"
layout(set = 1, binding = 0) uniform texture2D uTexture;
layout(set = 1, binding = 1) uniform sampler uSampler;

void main()
{
    float texAlpha = texture(sampler2D(uTexture, uSampler), fsin_TexCoord).a;
    if (WeatherParams.z > 1.5)
    {
        // Unmask: keep the actor shader's cut-out holes (4 x vertex alpha x texel alpha under 0.375), so the shadow stays
        // on the ground seen through them.
        if (4.0 * fsin_VertexAlpha * texAlpha < 0.375) discard;
        fsout_Color = vec4(0.0, 0.0, 0.0, 1.0);
        return;
    }
    // The flattened silhouette casts whatever the texture alpha; the texel is read only to keep the texture coordinate.
    float keep = step(-1e30, texAlpha);
    // Mask pass: the share of light left (1 - opacity); the reset and apply passes write 1.
    float remaining = WeatherParams.z > 0.5 ? 1.0 - fsin_Opacity * keep : 1.0;
    fsout_Color = vec4(0.0, 0.0, 0.0, remaining);
}
";

        /// <summary>
        /// The circles of a frame in one instanced draw (#736): per instance the feet and radius, the ground plane and the
        /// opacity and pull; the scene uniform gives only the camera and the pass (WeatherParams.z).
        /// </summary>
        public const string DiscVertexShaderGlsl = @"#version 450

layout(location = 0) in vec2 Corner;
layout(location = 1) in vec4 CentreRadius;
layout(location = 2) in vec4 Plane;
layout(location = 3) in vec2 OpacityPull;

layout(location = 0) out vec2 fsin_Disc;
layout(location = 1) flat out float fsin_Opacity;
" + SceneUniforms + PullTowardEye + @"
void main()
{
    // A disc of radius CentreRadius.w at the feet (CentreRadius.xyz), dropped onto the ground plane.
    vec3 worldPos = CentreRadius.xyz + vec3(Corner.x * CentreRadius.w, 0.0, Corner.y * CentreRadius.w);
    vec3 n = Plane.xyz;
    worldPos.y = (Plane.w - n.x * worldPos.x - n.z * worldPos.z) / max(n.y, 0.1);
    fsin_Disc = Corner;
    fsin_Opacity = OpacityPull.x;
    gl_Position = PullTowardEye(worldPos, OpacityPull.y);
}
";

        public const string DiscFragmentShaderGlsl = @"#version 450

layout(location = 0) in vec2 fsin_Disc;
layout(location = 1) flat in float fsin_Opacity;

layout(location = 0) out vec4 fsout_Color;
" + SceneUniforms + @"
void main()
{
    float r = length(fsin_Disc);
    if (r > 1.0) discard;
    // Dark in the middle, soft toward the rim (retail Normal-setting circles, image-12.png).
    float shade = fsin_Opacity * (1.0 - smoothstep(0.55, 1.0, r));
    float remaining = WeatherParams.z > 0.5 ? 1.0 - shade : 1.0;
    fsout_Color = vec4(0.0, 0.0, 0.0, remaining);
}
";

        /// <summary>
        /// One triangle over the whole target for the reset and apply passes (#736): it writes alpha 1, and the pass's blend
        /// either resets the target's alpha to 1 or multiplies the colour by it. Where no shadow fell the alpha is 1 by then,
        /// so the colour is multiplied by exactly 1.
        /// </summary>
        public const string FullScreenVertexShaderGlsl = @"#version 450
void main()
{
    vec2 corner = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
    gl_Position = vec4(corner * 2.0 - 1.0, 0.0, 1.0);
}
";

        public const string FullScreenFragmentShaderGlsl = @"#version 450
layout(location = 0) out vec4 fsout_Color;
void main()
{
    fsout_Color = vec4(0.0, 0.0, 0.0, 1.0);
}
";
    }
}
