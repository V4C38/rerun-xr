#ifndef RERUN_IMAGE_SAMPLING
#define RERUN_IMAGE_SAMPLING
Texture2D<float4> _MainTex;
float4 _MainTex_TexelSize;
float4 ImageAt(int2 p)
{
    p=clamp(p,int2(0,0),int2(_MainTex_TexelSize.zw)-1);
    float4 value=_MainTex.Load(int3(p,0));
    return float4(value.rgb*value.a,value.a);
}
float4 ImageCubicWeights(float t){float t2=t*t,t3=t2*t;return .5*float4(-t3+2*t2-t,3*t3-5*t2+2,-3*t3+4*t2+t,t3-t2);}
// Input textures are sRGBA; GPU texture loading decodes RGB to linear first.
// Filter premultiplied linear colors, matching original rectangle_fs.wgsl.
float4 FilteredImage(float2 uv,uint magnification,uint minification)
{
    float2 pixel=uv*_MainTex_TexelSize.zw-.5;
    uint filter=fwidth(pixel.x)<1.0?magnification:minification;
    int2 cell=int2(floor(pixel));float2 f=frac(pixel);
    if(filter==1u)return ImageAt(int2(floor(pixel+.5)));
    if(filter==2u)return lerp(lerp(ImageAt(cell),ImageAt(cell+int2(1,0)),f.x),lerp(ImageAt(cell+int2(0,1)),ImageAt(cell+int2(1,1)),f.x),f.y);
    float4 wx=ImageCubicWeights(f.x),wy=ImageCubicWeights(f.y),color=0;
    [unroll]for(int y=0;y<4;y++){float4 row=0;[unroll]for(int x=0;x<4;x++)row+=ImageAt(cell+int2(x-1,y-1))*wx[x];color+=row*wy[y];}
    return saturate(color);
}
#endif
