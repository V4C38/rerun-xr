#ifndef RERUN_XR_DEPTH_INTERPOLATION
#define RERUN_XR_DEPTH_INTERPOLATION

// Host admission restricts this path to matching indexed uint16 millimetre grids.
ByteAddressBuffer _NextDepth;
float _DepthInterpolation;

uint InterpolationDepth(ByteAddressBuffer buffer, uint pixel)
{
    uint offset = _DepthValuesOffset + pixel * 2u;
    return (buffer.Load(offset & ~3u) >> ((offset & 2u) * 8u)) & 65535u;
}

bool SmoothDepthNeighbour(uint pixel, uint ray, int depth, int nextDepth)
{
    uint offset = uint(_DepthIndicesOffset) + pixel * 4u;
    if (_Depth.Load(offset) != ray || _NextDepth.Load(offset) != ray) return false;
    int a = int(InterpolationDepth(_Depth, pixel)), b = int(InterpolationDepth(_NextDepth, pixel));
    return a > 0 && b > 0 && abs(a - depth) <= 20 && abs(b - nextDepth) <= 20;
}

float PresentedDepth(uint pixel, float recorded)
{
    if (_DepthInterpolation <= 0 || recorded <= 0) return recorded;
    uint width = DepthWidth(), column = pixel % width;
    if (column == 0u || column + 1u == width || pixel < width || pixel + width >= DepthCount())
        return recorded;
    uint offset = uint(_DepthIndicesOffset) + pixel * 4u;
    uint ray = _Depth.Load(offset);
    if (_NextDepth.Load(offset) != ray) return recorded;
    int current = int(InterpolationDepth(_Depth, pixel)), next = int(InterpolationDepth(_NextDepth, pixel));
    if (next == 0 || current == next || abs(current - next) > 20) return recorded;
    uint stride = uint(_Sample.z), sourceWidth = uint(_SourceSize.x);
    uint rayColumn = ray % sourceWidth, rayRow = ray / sourceWidth;
    if (rayColumn < stride || rayColumn + stride >= sourceWidth ||
        rayRow < stride || rayRow + stride >= uint(_SourceSize.y)) return recorded;
    uint rowStep = stride * sourceWidth;
    if (!SmoothDepthNeighbour(pixel - 1u, ray - stride, current, next) ||
        !SmoothDepthNeighbour(pixel + 1u, ray + stride, current, next) ||
        !SmoothDepthNeighbour(pixel - width, ray - rowStep, current, next) ||
        !SmoothDepthNeighbour(pixel + width, ray + rowStep, current, next)) return recorded;
    return lerp(recorded, float(next) / _DepthMeter, _DepthInterpolation);
}
#endif
