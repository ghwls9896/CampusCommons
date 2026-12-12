Shader "Hidden/CampusCommons/WitnessLight"
{
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Opaque" }
        Pass
        {
            ZWrite Off Cull Off ZTest Always
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct Varyings { float4 position : SV_POSITION; float2 uv : TEXCOORD0; };
            float4 _Tint, _Shot; // aspect, unscaled time, impact, verdict light
            float4 _Floor; // projected feet, subject size, focus frame
            float _Pan;

            Varyings vert(appdata_base v)
            {
                Varyings o;
                o.position = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                return o;
            }

            float hash(float2 p)
            {
                float3 q = frac(p.xyx * float3(.1031, .1030, .0973));
                q += dot(q, q.yzx + 33.33);
                return frac((q.x + q.y) * q.z);
            }

            float dust(float2 p, float t)
            {
                float2 grid = p * 11 - float2(.11, .28) * t;
                float2 cell = floor(grid);
                float n = hash(cell);
                float2 d = frac(grid) - .5 + .7 * (float2(n, hash(cell + 12)) - .5);
                float spark = saturate(1 - length(d) * 19);
                return spark * spark * (.5 + .5 * sin(t * 1.8 + 34 * n));
            }

            fixed4 frag(Varyings input) : SV_Target
            {
                float2 uv = input.uv;
                float2 p = (uv - .5) * float2(_Shot.x, 1);
                float t = _Shot.y;
                float flash = _Shot.z;
                float burst = _Shot.w;
                p.x += _Pan * .48;
                float r = length(p);
                float3 accent = _Tint.rgb;
                float3 gold = float3(1, .81, .48);
                float3 base = float3(.022, .027, .051);
                // Soft banks of light behind the subject and a moving overhead beam.
                float width = .14 + (1 - uv.y) * .48;
                float x = abs(p.x / width);
                float cone = 1 - smoothstep(.36, 1.06, x);
                float beam = sin(19 * x + .5 * t) * .026 + sin(46 * x - .22 * t) * .009;
                float3 c = base + accent * (.11 + .18 * cone + .33 * saturate(1 - r * 1.8));
                c += (.12 + beam) * cone * (.36 + uv.y) * (gold + accent);
                c += gold * .25 * exp(-6 * length(float2(p.x, uv.y - 1)));
                // Brass rings and radial ticks sit behind the live model.
                float angle = atan2(p.y, p.x + .000001);
                float tick = abs(frac(angle * 19.09859 + t * .25) - .5);
                float ring = saturate(1 - abs(r - .327) * 690) + .48 * saturate(1 - abs(r - .354) * 710);
                ring += step(.42, tick) * step(abs(r - .341), .005);
                c += ring * (.15 + .22 * burst) * (gold + accent * .3);
                float ray = max(0, sin(29 * angle + t * .6) * .55 + sin(54 * angle - t) * .45);
                c += (burst * .34 + flash * .55) * ray * ray * smoothstep(.14, .49, r) * (gold + accent);
                // The viewfinder closes on the final heartbeat and locks on a successful arrest.
                float frame = _Floor.w;
                float2 corner = abs(p) - float2(.47 - .12 * frame, .29 - .035 * frame);
                float stroke = 1 - smoothstep(.002, .005, abs(max(corner.x, corner.y)));
                float edge = smoothstep(-.075, -.065, min(corner.x, corner.y));
                c += stroke * edge * saturate(frame * 2) * (gold * .8 + accent * .4);

                // Keep the contact shadow beneath the model during the dolly and pan.
                float2 floorP = (uv - _Floor.xy) * float2(_Shot.x, 5) * (.5 / _Floor.z);
                float pool = length(floorP);
                c += accent * .29 * (1 - smoothstep(.28, .64, pool));
                c *= 1 - .77 * exp(-17 * dot(floorP, floorP));
                c *= smoothstep(0, .19, uv.y) * .75 + .25;
                c *= 1 - .77 * smoothstep(.32, .93, r);
                c += (.57 + burst) * (gold + accent * .5) * (dust(p, t) + .6 * dust(p * 1.6, t * 1.4));
                c += flash * .32 * (gold + accent);
                return fixed4(c, 1);
            }
            ENDCG
        }
    }
}
