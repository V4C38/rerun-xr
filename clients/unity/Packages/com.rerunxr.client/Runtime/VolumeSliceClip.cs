using System;
namespace RerunXR.Client
{
    /// <summary>A retained source half-space in normalized volume texture coordinates.
    /// Tensor dimensions are k,j,i; texture coordinates are x,y,z. Display flips
    /// never change the source index or retained anatomical side.</summary>
    public readonly struct VolumeSliceClip
    {
        public readonly float X,Y,Z,W;
        public VolumeSliceClip(float x,float y,float z,float w){X=x;Y=y;Z=z;W=w;}
        public static VolumeSliceClip ForSourceDimension(int dimension,long index,long count)
        {
            if(dimension<0||dimension>2)throw new ArgumentOutOfRangeException(nameof(dimension));
            if(count<=0||index<0||index>=count)throw new ArgumentOutOfRangeException(nameof(index));
            float offset=-(float)((index+.5)/(double)count);
            return new VolumeSliceClip(dimension==2?1:0,dimension==1?1:0,dimension==0?1:0,offset);
        }
        /// <summary>CPU oracle for the shader's ray/half-space interval intersection.</summary>
        public bool ClipRay(float originX,float originY,float originZ,float directionX,float directionY,float directionZ,ref float start,ref float end)
        {
            float height=X*originX+Y*originY+Z*originZ+W,slope=X*directionX+Y*directionY+Z*directionZ;
            if(Math.Abs(slope)<1e-7f)return height<=0&&end>start;
            float cut=-height/slope;
            if(slope>0)end=Math.Min(end,cut);else start=Math.Max(start,cut);
            return end>start;
        }
    }
}
