#ifndef RERUN_XR_DEPTH_PROJECTION
#define RERUN_XR_DEPTH_PROJECTION
ByteAddressBuffer _Depth;
StructuredBuffer<uint> _PositivePixels;
uint _PositiveCount;
// q<samples<=count<=230400. Splitting q into base-256 digits keeps
// every intermediate below118M while exactly computing floor(q*count/samples).
uint DepthSampleOrdinal(uint q,uint count,uint samples)
{
    uint r=count%samples,a=(q>>8u)*r;
    return q*(count/samples)+(a/samples)*256u+((a%samples)*256u+(q&255u)*r)/samples;
}
uint DepthSamplePixel(uint q,uint samples){return _PositivePixels[DepthSampleOrdinal(q,_PositiveCount,samples)];}
float4 _Intrinsics;
float4x4 _CameraToRoot;
uint _DepthFormat, _DepthDataType, _DepthValuesOffset;
int _DepthIndicesOffset;
float _DepthMeter;
int _ScalarExponent;
float4 _Sample, _SourceSize;
uint DepthWidth() { return _Depth.Load(0) & 65535; }
uint DepthCount() { uint wh = _Depth.Load(0); return (wh & 65535) * (wh >> 16); }
uint DepthByte(uint offset) { return (_Depth.Load(offset & ~3u) >> ((offset & 3u) * 8u)) & 255u; }
uint DepthWord(uint offset) { return DepthByte(offset) | (DepthByte(offset+1u)<<8u); }
// IEEE754 binary64 -> shader float. Raw precision is retained in DPTH/CPU readers;
// the portable Android shader path deliberately uses finite float32 arithmetic.
float DepthDouble(uint offset)
{
    uint lo=_Depth.Load(offset),hi=_Depth.Load(offset+4u),exponent=(hi>>20u)&2047u;
    float sign=(hi&0x80000000u)!=0u?-1.0:1.0;
    if(exponent==2047u)return asfloat((hi&0x80000000u)|0x7f800000u|((hi&0xfffffu)!=0u||lo!=0u?0x400000u:0u));
    if(exponent==0u)return sign*ldexp(float(hi&0xfffffu)/1048576.0+float(lo)/4503599627370496.0,-1022-_ScalarExponent);
    return sign*ldexp(1.0+float(hi&0xfffffu)/1048576.0+float(lo)/4503599627370496.0,int(exponent)-1023-_ScalarExponent);
}
float DepthScalarUnscaled(uint pixel)
{
    uint type=_DepthDataType,bytes=(type==6u||type==7u)?1u:(type==8u||type==9u||type==33u)?2u:(type==10u||type==11u||type==34u)?4u:8u;
    uint offset=_DepthValuesOffset+pixel*bytes;
    if(type==7u)return float(int(DepthByte(offset)<<24u)>>24);
    if(type==6u)return float(DepthByte(offset));
    if(type==9u)return float(int(DepthWord(offset)<<16u)>>16);
    if(type==8u)return float(DepthWord(offset));
    if(type==11u)return float(asint(_Depth.Load(offset)));
    if(type==10u)return float(_Depth.Load(offset));
    if(type==33u)return f16tof32(DepthWord(offset));
    if(type==34u)return asfloat(_Depth.Load(offset));
    if(type==35u)return DepthDouble(offset);
    uint lo=_Depth.Load(offset),hi=_Depth.Load(offset+4u);
    if(type==13u && (hi&0x80000000u)!=0u){lo=~lo+1u;hi=~hi+(lo==0u?1u:0u);return -(float(hi)*4294967296.0+float(lo));}
    return float(hi)*4294967296.0+float(lo);
}
float DepthScalar(uint pixel) { float value=DepthScalarUnscaled(pixel);return _DepthDataType==35u?value:ldexp(value,-_ScalarExponent); }
float DepthValue(uint pixel) { return DepthScalar(pixel)/_DepthMeter; }
float2 DepthSourcePixel(uint pixel)
{
    if(_DepthIndicesOffset>=0){uint source=_Depth.Load(uint(_DepthIndicesOffset)+pixel*4u);uint width=uint(_SourceSize.x);return float2(source%width,source/width);}
    return _Sample.xy+float2(pixel%DepthWidth(),pixel/DepthWidth())*_Sample.z;
}
float3 BackprojectDepth(uint pixel, float z)
{
    float2 xy=(DepthSourcePixel(pixel)-_Sample.xy)/_Sample.z;
    return mul(_CameraToRoot, float4((xy - _Intrinsics.zw) * z / _Intrinsics.xy, z, 1)).xyz;
}
#endif
