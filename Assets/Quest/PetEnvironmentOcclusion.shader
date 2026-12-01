Shader "MRPet/Environment Occlusion"
{
    Properties
    {
        [PerRendererData] _MainTex ("Albedo", 2D) = "white" {}
        _Color ("Color", Color) = (1,1,1,1)
        _FootDepthBias ("Foot Depth Bias", Range(0,0.03)) = 0
        [PerRendererData] _MRPetSurfaceHeight ("Surface height", Float) = 0
        [PerRendererData] _MRPetGrounded ("Grounded", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull [_Cull]
        ZWrite Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #pragma multi_compile _ SOFT_OCCLUSION
            #include "UnityCG.cginc"
            #include "Packages/com.meta.xr.sdk.core/Shaders/EnvironmentDepth/BiRP/EnvironmentOcclusionBiRP.cginc"

            sampler2D _MainTex;
            fixed4 _Color;
            float _FootDepthBias;
            float _MRPetSurfaceHeight;
            float _MRPetGrounded;

            struct Attributes
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                META_DEPTH_VERTEX_OUTPUT(1)
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_OUTPUT(Varyings, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.position = UnityObjectToClipPos(input.vertex);
                output.uv = input.uv;
                META_DEPTH_INITIALIZE_VERTEX_OUTPUT(output, input.vertex);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half4 color = tex2D(_MainTex, input.uv) * _Color;
                #if defined(SOFT_OCCLUSION)
                    // Narrow the low-opacity fringe while keeping the SDK's soft depth transition.
                    float footWeight = 1.0 - smoothstep(0.0, 0.025, input.posWorld.y - _MRPetSurfaceHeight);
                    float bias = _MRPetGrounded * _FootDepthBias * footWeight;
                    float visibility = META_DEPTH_GET_OCCLUSION_VALUE(input, bias);
                    color.a *= smoothstep(0.18, 0.90, visibility);
                #endif
                color.rgb *= color.a;
                return color;
            }
            ENDCG
        }
    }
}
