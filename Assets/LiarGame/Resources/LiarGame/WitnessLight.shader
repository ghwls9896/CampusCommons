Shader "Hidden/CampusCommons/WitnessLight"
{
    Properties { [PerRendererData] _MainTex ("Texture", 2D) = "white" {} }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Pass
        {
            ZWrite Off Cull Off ZTest Always
            Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float4 _Tint, _Shot; // aspect, time, time since cut, verdict flag
            struct Varyings { float4 position : SV_POSITION; float2 uv : TEXCOORD0; };
            Varyings vert(appdata_base v)
            {
                Varyings o;
                o.position = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                return o;
            }

            float hash(float2 p)
            {
                float3 q = frac(p.xyx * float3(.1031, .1030, .0973));
                q += dot(q, q.yzx + 33.33);
                return frac((q.x + q.y) * q.z);
            }

            float sparks(float2 p, float t)
            {
                float2 q = p * 9 - float2(.47, 1.4) * t;
                float2 cell = floor(q);
                float n = hash(cell);
                float2 d = frac(q) - .5 + .65 * (float2(n, hash(cell + 7)) - .5);
                float2 axis = float2(sin(n * 11 + t), cos(n * 11 + t));
                float2 uv = float2(dot(d, axis), dot(d, float2(axis.y, -axis.x)));
                float sparkle = saturate(1 - length(uv * float2(12, 56)));
                sparkle += saturate(1 - length(uv * float2(56, 12)));
                return sparkle * (.55 + .45 * sin(t * 4 + n * 27));
            }

            fixed4 frag(Varyings input) : SV_Target
            {
                float2 center = input.uv - .5;
                float2 p = center * float2(_Shot.x, 1);
                float t = _Shot.y, age = _Shot.z, final = _Shot.w;
                float r = length(p);
                float a = atan2(p.y, p.x + .00001);
                float edge = smoothstep(.26, .69, length(center));
                float thump = exp(-age * 8);
                float flash = thump * (.12 + .24 * final);
                float outside = smoothstep(.18, .47, r);
                float3 light = _Tint.rgb;
                float streak = saturate(sin(a * 47 + .65 * t) * .55 + sin(a * 93 - .52 * t) * .45);
                float3 c = light * streak * streak * outside * (.07 + .46 * final + thump * .42);
                // A quick expanding shock wave, then a halo of rotating brass ticks.
                float wave = saturate(1 - abs(r - (.22 + .9 * age)) * 70);
                float tick = smoothstep(.39, .47, abs(frac(a * 19.09859 + t * .36) - .5));
                float rim = saturate(1 - abs(r - .371) * 600) + tick * step(abs(r - .39), .009);
                c += light * (wave * thump * 1.6 + rim * final * .45);
                c += (.33 + 1.45 * final) * (light + .26) * outside * (sparks(p, t) + .52 * sparks(p * 1.6, t * 1.4));
                c += flash * light + edge * light * (.055 + .11 * final);
                float shade = edge * (.65 + .15 * sin(5 * t)) + .13 * final * outside;
                shade += .54 * final * smoothstep(.77, .91, input.uv.y);
                return fixed4(c, saturate(shade));
            }
            ENDCG
        }
    }
}
