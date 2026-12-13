Shader "Campus/Salon contact" {
 Properties{ _Color ("Tint",Color)=(.08,.04,.02,.5) }
 SubShader{
 Tags{"Queue"="Transparent-20" "RenderType"="Transparent"}
 Pass{
 Blend SrcAlpha OneMinusSrcAlpha
 ZWrite Off Cull Off
 CGPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #include "UnityCG.cginc"
 fixed4 _Color;
 struct v {float4 pos:SV_POSITION; float2 uv:TEXCOORD0;};
 v vert(appdata_base i){v o;o.pos=UnityObjectToClipPos(i.vertex);o.uv=i.texcoord.xy*2-1;return o;}
 fixed4 frag(v i):SV_Target{float f=saturate(1-dot(i.uv,i.uv));return fixed4(_Color.rgb,_Color.a*f*f);}
 ENDCG
 }
 }
}
