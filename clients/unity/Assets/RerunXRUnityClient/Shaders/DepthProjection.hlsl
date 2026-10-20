#ifndef RERUN_XR_DEPTH_PROJECTION
#define RERUN_XR_DEPTH_PROJECTION
ByteAddressBuffer _Depth;
float4 _Intrinsics;
float4x4 _CameraToRoot;
uint DepthWidth() { return _Depth.Load(0) & 65535; }
uint DepthCount() { uint wh = _Depth.Load(0); return (wh & 65535) * (wh >> 16); }
float DepthValue(uint pixel) { return ((_Depth.Load(12 + (pixel / 2) * 4) >> ((pixel & 1) * 16)) & 65535) / asfloat(_Depth.Load(8)); }
float3 BackprojectDepth(uint pixel, float z)
{
    float2 xy = float2(pixel % DepthWidth(), pixel / DepthWidth());
    return mul(_CameraToRoot, float4((xy - _Intrinsics.zw) * z / _Intrinsics.xy, z, 1)).xyz;
}
#endif
