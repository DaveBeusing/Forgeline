namespace ForgeLine.Presentation;

/// <summary>Adds the lights of GraphicsLocalLightFrame to terrain and object shading. Local lights cast no shadows.</summary>
internal static class LocalLightShader
{
    // Needs PbrDirect. At most eight lights can reach a grid cell.
    internal const string Lighting = """
        #if LOCAL_LIGHTS
        float3 LocalLighting(float3 position,float3 albedo,float metallic,float roughness,float3 n,float3 v) {
            float2 grid=(position.xz-LocalLightGrid.xy)*LocalLightGrid.z;
            if(LocalLightGrid.w<1 || any(grid<0) || any(grid>=32)) return 0;
            uint cell=(uint)grid.y*32+(uint)grid.x;
            uint4 pair=LocalLightCells[cell>>1];
            uint2 packed=(cell&1)!=0 ? pair.zw : pair.xy;
            float3 result=0;
            [loop] for(uint i=0;i<8;i++) {
                uint number=((i<4 ? packed.x : packed.y)>>((i&3)*8))&255;
                if(number==0) break;
                float4 source=LocalLightData[(number-1)*2];
                float3 offset=source.xyz-position;
                float share=dot(offset,offset)/(source.w*source.w);
                if(share>=1) continue;
                float window=1-share*share;
                result+=PbrDirect(albedo,metallic,roughness,n,v,PbrNormalize(offset,n))*
                    LocalLightData[(number-1)*2+1].rgb*(window*window/(1+16*share));
            }
            return result;
        }
        #endif

        """;
}
