#ifndef RERUN_XR_SPLAT_DATA_INCLUDED
#define RERUN_XR_SPLAT_DATA_INCLUDED
// 64-byte immutable tile directory, shared with SplatResidency.TileDirectory.
struct SplatTileDirectory {uint4 location;float4 minimum;float4 quantization;uint4 sh;};
ByteAddressBuffer _SplatRaw;
StructuredBuffer<SplatTileDirectory> _SplatTiles;
// Eight explicit column vectors avoid platform-dependent structured-matrix packing.
struct SplatAffine {float4 w0,w1,w2,w3,i0,i1,i2,i3;};
float4x4 SplatWorldMatrix(SplatAffine a){return transpose(float4x4(a.w0,a.w1,a.w2,a.w3));}
float4x4 SplatInverseMatrix(SplatAffine a){return transpose(float4x4(a.i0,a.i1,a.i2,a.i3));}
StructuredBuffer<SplatAffine> _SplatAffines;
float4x4 _SceneFromSource,_SourceFromScene;
uint _SplatSourceCount,_SplatTileCount,_SplatCount;
uint SplatHalfBits(uint address){uint word=_SplatRaw.Load(address&~3u);return(word>>((address&2u)*8u))&65535u;}
float SplatHalf(uint address){return f16tof32(SplatHalfBits(address));}
SplatTileDirectory SplatTileFor(uint source){uint low=0,high=_SplatTileCount;while(low+1<high){uint mid=(low+high)/2;if(_SplatTiles[mid].location.y<=source)low=mid;else high=mid;}return _SplatTiles[low];}
struct SplatData{float3 center;float3 scale;float4 quaternion;float4 rgba;uint shAddress;uint coefficients;};
float4 SplatQuaternion(uint packed){
    uint largest=packed>>30;
    float3 stored=(float3(packed&1023u,(packed>>10)&1023u,(packed>>20)&1023u)/1023.0*2-1)*0.7071067811865476;
    float omitted=sqrt(max(0,1-dot(stored,stored)));
    // Explicit lanes also compile on Metal, which rejects dynamic vector l-values.
    float4 q=largest==0?float4(omitted,stored):largest==1?float4(stored.x,omitted,stored.yz):largest==2?float4(stored.xy,omitted,stored.z):float4(stored,omitted);
    return normalize(q);
}
SplatData SplatRead(uint source){SplatTileDirectory tile=SplatTileFor(source);uint local=source-tile.location.y;uint address=tile.location.x+local*24;SplatData s;s.center=tile.minimum.xyz+float3(SplatHalfBits(address),SplatHalfBits(address+2),SplatHalfBits(address+4))*tile.quantization.xyz;s.scale=float3(SplatHalf(address+8),SplatHalf(address+10),SplatHalf(address+12));s.quaternion=SplatQuaternion(_SplatRaw.Load(address+16));uint rgba=_SplatRaw.Load(address+20);s.rgba=float4(rgba&255u,(rgba>>8)&255u,(rgba>>16)&255u,rgba>>24)/255.;s.coefficients=tile.location.w;s.shAddress=tile.sh.x+local*s.coefficients*6;return s;}
float3x3 SplatRotation(float4 q){float x=q.x,y=q.y,z=q.z,w=q.w;return float3x3(1-2*(y*y+z*z),2*(x*y-w*z),2*(x*z+w*y),2*(x*y+w*z),1-2*(x*x+z*z),2*(y*z-w*x),2*(x*z-w*y),2*(y*z+w*x),1-2*(x*x+y*y));}
float3 SplatSH(SplatData s,float3 dir){float3 c[15];for(uint i=0;i<s.coefficients;i++){uint a=s.shAddress+i*6;c[i]=float3(SplatHalf(a),SplatHalf(a+2),SplatHalf(a+4));}float x=dir.x,y=dir.y,z=dir.z;float3 result=-0.4886025119029199*y*c[0]+0.4886025119029199*z*c[1]-0.4886025119029199*x*c[2];if(s.coefficients<=3)return result;float xx=x*x,yy=y*y,zz=z*z,xy=x*y,yz=y*z,xz=x*z;
result+=1.0925484305920792*xy*c[3]-1.0925484305920792*yz*c[4]+0.31539156525252005*(2*zz-xx-yy)*c[5]-1.0925484305920792*xz*c[6]+0.5462742152960396*(xx-yy)*c[7];if(s.coefficients<=8)return result;
result+=-0.5900435899266435*y*(3*xx-yy)*c[8]+2.890611442640554*xy*z*c[9]-0.4570457994644658*y*(4*zz-xx-yy)*c[10]+0.3731763325901154*z*(2*zz-3*xx-3*yy)*c[11]-0.4570457994644658*x*(4*zz-xx-yy)*c[12]+1.445305721320277*z*(xx-yy)*c[13]-0.5900435899266435*x*(xx-yy)*c[14];return result;}
float3 SplatLinear(float3 c){return float3(c.x<=0.04045?c.x/12.92:pow((c.x+.055)/1.055,2.4),c.y<=.04045?c.y/12.92:pow((c.y+.055)/1.055,2.4),c.z<=.04045?c.z/12.92:pow((c.z+.055)/1.055,2.4));}
float3 SplatSrgb(float3 c){return float3(c.x<=.0031308?12.92*c.x:1.055*pow(c.x,.41666)-.055,c.y<=.0031308?12.92*c.y:1.055*pow(c.y,.41666)-.055,c.z<=.0031308?12.92*c.z:1.055*pow(c.z,.41666)-.055);}
#endif
