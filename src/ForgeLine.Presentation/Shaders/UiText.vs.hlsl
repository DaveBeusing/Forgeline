struct In { float2 Position:POSITION; float4 Color:COLOR; float2 Uv:TEXCOORD; };
struct Out { float4 Position:SV_Position; float4 Color:COLOR; float2 Uv:TEXCOORD; };
Out VSMain(In v) { Out o; o.Position=float4(v.Position,0,1); o.Color=v.Color; o.Uv=v.Uv; return o; }
