namespace PerfilCerto.Hardware;

/// <summary>
/// Shaders do teste 3D (HLSL, compilados pelo d3dcompiler do Windows na hora). A cena é toda
/// gerada no shader, sem modelos nem arquivos: um túnel de formas calculado por ray marching
/// (sombras suaves, oclusão de ambiente, reflexo e névoa: pesa nas unidades de cálculo) e
/// milhares de cubos texturizados com várias luzes (pesa no rasterizador, nas texturas e na
/// escrita de pixels). A carga de cada teste gráfico vem do buffer (passos, cubos, luzes). O
/// resultado depende só do buffer: o mesmo tempo gera exatamente a mesma imagem, e é assim que
/// um quadro errado (artefato de clock instável) aparece.
/// </summary>
internal static class Render3DShaders
{
    public const string Source = """
cbuffer Frame : register(b0)
{
    float time;
    float aspect;
    float steps;
    float grid;
    float shadowSteps;
    float lights;
    float aoSamples;
    float reflSteps;
};

Texture2D albedoTex : register(t0);
SamplerState samp : register(s0);

// ---------- fundo: ray marching ----------
struct FullOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

FullOut VSFull(uint id : SV_VertexID)
{
    FullOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0.9999, 1);
    o.uv = uv;
    return o;
}

float sdf(float3 p)
{
    float3 q = p;
    float c = cos(p.z * 0.15), s = sin(p.z * 0.15);
    q.xy = float2(c * q.x - s * q.y, s * q.x + c * q.y);
    float3 r = frac(q * 0.25) * 4.0 - 2.0;
    float sphere = length(r) - 0.85;
    float3 b = abs(r) - 0.65;
    float box = length(max(b, 0.0)) + min(max(b.x, max(b.y, b.z)), 0.0) - 0.08;
    float tunnel = 6.0 - length(q.xy);
    return min(max(sphere, -box * 0.5), tunnel);
}

float3 normalAt(float3 p)
{
    float3 e = float3(0.002, 0, 0);
    return normalize(float3(sdf(p + e.xyy) - sdf(p - e.xyy),
                            sdf(p + e.yxy) - sdf(p - e.yxy),
                            sdf(p + e.yyx) - sdf(p - e.yyx)));
}

float march(float3 ro, float3 rd, int n)
{
    float t = 0.0;
    [loop] for (int k = 0; k < n; k++)
    {
        float d = sdf(ro + rd * t);
        t += d * 0.7;
        if (d < 0.0005 || t > 60.0) break;
    }
    return t;
}

float3 shade(float3 pos, float t)
{
    float3 nrm = normalAt(pos);
    float3 l = normalize(float3(0.6, 0.7, -0.4));
    float dif = saturate(dot(nrm, l));
    float sh = 1.0, st = 0.05;
    int ns = (int)shadowSteps;
    [loop] for (int j = 0; j < ns; j++)
    {
        float h = sdf(pos + l * st);
        sh = min(sh, 8.0 * h / st);
        st += clamp(h, 0.02, 0.5);
        if (h < 0.0005 || st > 20.0) break;
    }
    float ao = 1.0;
    int na = (int)aoSamples;
    [loop] for (int a = 1; a <= na; a++)
    {
        float hd = 0.08 * a;
        ao -= (hd - sdf(pos + nrm * hd)) * (0.5 / a);
    }
    float fog = exp(-0.045 * t);
    float3 tint = 0.5 + 0.5 * cos(float3(0.0, 2.0, 4.0) + pos.z * 0.3);
    return (0.12 + 0.88 * dif * saturate(sh)) * saturate(ao) * tint * fog;
}

float4 PSFull(FullOut i) : SV_Target
{
    float2 p = (i.uv * 2.0 - 1.0) * float2(aspect, -1.0);
    float3 ro = float3(0, 0, time * 2.0);
    float3 rd = normalize(float3(p, 1.6));
    float t = march(ro, rd, (int)steps);
    float3 pos = ro + rd * t;
    float3 col = shade(pos, t);
    int nr = (int)reflSteps;
    if (nr > 0)
    {
        float3 nrm = normalAt(pos);
        float3 rr = reflect(rd, nrm);
        float3 ro2 = pos + nrm * 0.01;
        float t2 = march(ro2, rr, nr);
        col = lerp(col, shade(ro2 + rr * t2, t + t2), 0.35);
    }
    return float4(col, 1.0);
}

// ---------- cubos ----------
static const float3 corners[8] =
{
    float3(-1, -1, -1), float3(1, -1, -1), float3(1, 1, -1), float3(-1, 1, -1),
    float3(-1, -1, 1), float3(1, -1, 1), float3(1, 1, 1), float3(-1, 1, 1)
};
static const uint indices[36] =
{
    0, 2, 1, 0, 3, 2,   4, 5, 6, 4, 6, 7,   0, 1, 5, 0, 5, 4,
    3, 6, 2, 3, 7, 6,   0, 4, 7, 0, 7, 3,   1, 2, 6, 1, 6, 5
};
static const float3 faceNormals[6] =
{
    float3(0, 0, -1), float3(0, 0, 1), float3(0, -1, 0), float3(0, 1, 0), float3(-1, 0, 0), float3(1, 0, 0)
};

struct CubeOut
{
    float4 pos : SV_Position;
    float3 nrm : NORMAL;
    float2 uv : TEXCOORD0;
    float3 world : TEXCOORD1;
};

float3 rotate(float3 v, float a)
{
    float c = cos(a), s = sin(a);
    float3 r = float3(c * v.x + s * v.z, v.y, -s * v.x + c * v.z);
    return float3(r.x, c * r.y - s * r.z, s * r.y + c * r.z);
}

CubeOut VSCube(uint vid : SV_VertexID, uint iid : SV_InstanceID)
{
    CubeOut o;
    uint g = (uint)grid;
    float3 local = corners[indices[vid]];
    float3 n = faceNormals[vid / 6];
    float angle = time + iid * 0.37;
    float3 center = float3((float)(iid % g) - (g - 1) * 0.5,
                           (float)((iid / g) % g) - (g - 1) * 0.5,
                           (float)(iid / (g * g)) * 3.0 + 4.0) * float3(0.32, 0.32, 1.0);
    float3 world = center + rotate(local, angle) * 0.11;
    float3 view = world - float3(0, 0, frac(time * 0.1) * 3.0);
    const float nearZ = 0.1, farZ = 100.0, f = 1.6;
    o.pos = float4(view.x * f / aspect, view.y * f, view.z * (farZ / (farZ - nearZ)) - nearZ * farZ / (farZ - nearZ), view.z);
    o.nrm = rotate(n, angle);
    o.uv = local.xy * 0.5 + 0.5 + local.z * 0.25;
    o.world = world;
    return o;
}

float4 PSCube(CubeOut i) : SV_Target
{
    float3 albedo = albedoTex.Sample(samp, i.uv * 2.0).rgb;
    float3 nrm = normalize(i.nrm);
    float3 col = albedo * 0.08;
    int nl = (int)lights;
    [loop] for (int k = 0; k < nl; k++)
    {
        float a = time * 0.7 + k * 0.785;
        float3 lp = float3(cos(a) * 3.0, sin(a) * 3.0, 6.0 + (k % 8) * 2.5 + (k / 8) * 20.0);
        float3 d = lp - i.world;
        float dist2 = dot(d, d);
        float3 l = d * rsqrt(dist2);
        float3 lc = 0.5 + 0.5 * cos(float3(0.0, 2.0, 4.0) + k);
        float spec = pow(saturate(dot(reflect(-l, nrm), float3(0, 0, -1))), 24.0);
        col += (albedo * saturate(dot(nrm, l)) + spec * 0.4) * lc * (6.0 / (1.0 + dist2));
    }
    return float4(col, 1.0);
}
""";
}
