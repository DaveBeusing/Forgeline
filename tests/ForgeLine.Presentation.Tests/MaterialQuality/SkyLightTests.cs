using System.Globalization;
using System.Numerics;
using ForgeLine.Game;
using Xunit;

namespace ForgeLine.Presentation.Tests.MaterialQuality;

[Collection("Native scene output")]
public sealed class SkyLightTests
{
    [Theory]
    [InlineData(0f)] [InlineData(.5f)] [InlineData(1f)]
    public void WhiteMaterialsStayWhiteInWhiteSurroundings(float metallic)
    {
        byte[] pixels = MaterialCapture.Capture($$"""
            float4 PSMain(float4 p:SV_Position):SV_Target {
                float least=9,most=0;
                [loop] for(int r=0;r<=20;r++) [loop] for(int a=1;a<=20;a++) {
                    float3 light=PbrAmbient(1,{{Text(metallic)}},r/20.0,a/20.0,1,1,1);
                    least=min(least,min(light.x,min(light.y,light.z))); most=max(most,max(light.x,max(light.y,light.z)));
                }
                return float4(least>=.98,most<=1.02,1,1);
            }
            """);
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, pixels[..4]);
    }

    [Theory]
    [InlineData(.2f, .8f)] [InlineData(.2f, .3f)] [InlineData(.5f, .7f)] [InlineData(.5f, .25f)] [InlineData(.8f, .9f)] [InlineData(.9f, .4f)] [InlineData(1f, .7f)]
    public void MirroredShareFitsTheSunlightOnTheSameMaterial(float roughness, float cosine)
    {
        Vector2 expected = Integrate(roughness, cosine);
        byte[] pixels = MaterialCapture.Capture($$"""
            float4 PSMain(float4 p:SV_Position):SV_Target { return float4(PbrMirrored({{Text(roughness)}},{{Text(cosine)}}),0,1); }
            """);
        Assert.InRange(pixels[0] / 255f, expected.X - .04f, expected.X + .04f);
        Assert.InRange(pixels[1] / 255f, expected.Y - .04f, expected.Y + .04f);
    }

    [Theory]
    [InlineData(MatchDaylight.ClearDay)] [InlineData(MatchDaylight.Overcast)] [InlineData(MatchDaylight.Dusk)] [InlineData(MatchDaylight.Night)]
    public void EverySkyKeepsTheLightThatItsPresetIsTunedTo(MatchDaylight daylight)
    {
        byte[] pixels = MaterialCapture.Capture(Sky(daylight) + """
            float4 PSMain(float4 p:SV_Position):SV_Target {
                SkyLight sky=Preset();
                float3 sum=0;
                [loop] for(int i=0;i<64;i++) [loop] for(int j=0;j<128;j++) {
                    float square=(i+.5)/64, angle=(j+.5)/128*6.2831853, flat=sqrt(1-square);
                    sum+=SkyReflection(sky,float3(flat*cos(angle),sqrt(square),flat*sin(angle)),0);
                }
                float3 error=abs(sum/(64*128)/sky.Mean-1);
                bool level=all(abs(SkyDiffuse(sky,float3(0,1,0))/sky.Mean-1)<.001);
                float3 away=normalize(float3(-sky.ToSun.x,0,-sky.ToSun.z));
                bool sided=all(SkyDiffuse(sky,-away)>SkyDiffuse(sky,away)) && all(SkyReflection(sky,sky.ToSun,.2)>SkyReflection(sky,float3(-sky.ToSun.x,sky.ToSun.y,-sky.ToSun.z),.2));
                return float4(all(error<.05),level,sided,1);
            }
            """);
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, pixels[..4]);
    }

    [Fact]
    public void HorizonSharesItsNumberWithTheToneMapping()
    {
        Span<float> constants = stackalloc float[SceneLightingSettings.ShaderConstantCount];
        foreach (SceneToneMappingMode mode in Enum.GetValues<SceneToneMappingMode>())
        foreach (Vector3 color in new Vector3[] { Vector3.Zero, new(.03f, .042f, .066f), new(.58f, .66f, .76f), Vector3.One })
        {
            (SceneLightingSettings.Default with { ToneMapping = mode, Horizon = color }).WriteShaderConstants(constants);
            int number = (int)constants[13];
            Assert.Equal(constants[13], number);
            Assert.Equal((int)mode, number & 1);
            Assert.True(number > 1);
            Vector3 root = new Vector3(number >> 1 & 127, number >> 8 & 127, number >> 15 & 127) / 127;
            Assert.InRange(Vector3.Distance(root * root, color), 0, .01f);
        }
        (SceneLightingSettings.Default with { Horizon = null }).WriteShaderConstants(constants);
        Assert.Equal(1, constants[13]);
        Assert.Throws<ArgumentOutOfRangeException>(() => (SceneLightingSettings.Default with { Horizon = new(2, 0, 0) }).Validate());
    }

    private static string Text(float value) => value.ToString("F6", CultureInfo.InvariantCulture);

    private static string Sky(MatchDaylight daylight)
    {
        float[] c = new float[SceneLightingSettings.ShaderConstantCount];
        MatchDaylightPresets.Lighting(daylight, SceneLightingSettings.Default).WriteShaderConstants(c);
        string Three(int at, float scale) => $"float3({Text(c[at] * scale)},{Text(c[at + 1] * scale)},{Text(c[at + 2] * scale)})";
        return $"SkyLight Preset() {{ return MakeSkyLight({Three(0, 1)},{Three(4, c[3])},{Three(8, c[7])},{Text(c[12])},{Text(c[13])}); }}\n";
    }

    /// <summary>The reflection of PbrDirect, summed over all directions. Y holds the part that a reflectance of zero has.</summary>
    private static Vector2 Integrate(float roughness, float noV)
    {
        const int steps = 256;
        double alpha = Math.Pow(Math.Max(.045, roughness), 2), a2 = alpha * alpha, all = 0, flat = 0, side = Math.Sqrt(1 - noV * noV);
        for (int i = 0; i < steps; i++)
        for (int j = 0; j < steps; j++)
        {
            double u = (i + .5) / steps, angle = Math.Tau * (j + .5) / steps, noH = Math.Sqrt((1 - u) / (1 + (a2 - 1) * u));
            double voH = Math.Sqrt(1 - noH * noH) * Math.Cos(angle) * side + noH * noV, noL = 2 * voH * noH - noV;
            if (noL <= 0 || voH <= 0) continue;
            double visible = 2 * noL * noV / (noL * Math.Sqrt(noV * noV * (1 - a2) + a2) + noV * Math.Sqrt(noL * noL * (1 - a2) + a2)) * voH / (noH * noV);
            all += visible; flat += visible * Math.Pow(1 - voH, 5);
        }
        return new((float)(all / (steps * steps)), (float)(flat / (steps * steps)));
    }
}
