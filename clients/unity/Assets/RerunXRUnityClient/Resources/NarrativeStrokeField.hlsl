#ifndef RERUN_NARRATIVE_STROKE_FIELD
#define RERUN_NARRATIVE_STROKE_FIELD
// Shared by the original colored volume and its background refraction: identical silhouettes.
void NarrativeStrokeField(float2 uv,float seed,float progress,out float3 color,out float amount,out float edge)
{
    float2 p=uv*2-1;float t=progress+seed;p.y+=.045*sin(p.x*2+seed);
    float a=exp(-pow((p.y-.13*sin(p.x*3+t))/.2,2)-pow((p.x+.22)/.7,2));
    float b=exp(-pow((p.y+.28+.1*sin(p.x*4-t))/.17,2)-pow((p.x-.2)/.65,2));
    float c=exp(-pow((p.y-.28)/.19,2)-pow((p.x-.25)/.5,2));
    amount=a+b+c;color=(float3(.1,.42,.86)*a+float3(.53,.85,.65)*b+float3(.96,.75,.38)*c)/max(.001,amount);
    edge=(1-smoothstep(.55,.98,abs(p.x)))*smoothstep(-1,1,progress*5-1.5-p.x)*smoothstep(0,.18,min(min(uv.x,1-uv.x),min(uv.y,1-uv.y)));
}
// The same three smooth lobes define physical depth and optical density.
void NarrativeCloudField(float3 position,float seed,float progress,out float3 color,out float density)
{
    float amount,edge;NarrativeStrokeField(position.xy,seed,progress,color,amount,edge);
    float halfDepth=.5*saturate(amount/1.6)*sqrt(max(0,edge));
    float z=abs(position.z-.5)/max(1e-5,halfDepth);
    float support=1-smoothstep(.65,1,z);
    density=amount*edge*exp(-2*z*z)*support*support;
}
#endif
