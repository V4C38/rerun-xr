#ifndef RERUN_XR_SURFACE_GAZE
#define RERUN_XR_SURFACE_GAZE
// Shared world-space gaze sample. UI shaders opt in; recorded 3D shaders do not.
float4 _RerunGazeOrigin,_RerunGazeDirection;
float _RerunGazeValid,_RerunGazeRadius,_RerunGazeGain;
float3 RerunSurfaceGaze(float3 color,float3 worldPosition)
{
    float distance=length(cross(worldPosition-_RerunGazeOrigin.xyz,_RerunGazeDirection.xyz))/max(.001,_RerunGazeRadius);
    float strength=_RerunGazeValid*_RerunGazeGain*exp(-2*distance*distance);
    return color+max(color,.015)*strength+float3(.012,.012,.012)*_RerunGazeValid*exp(-8*distance*distance);
}
#endif
