using System;
namespace RerunXR.Client
{
    /// <summary>A reversible physical travel gate at an exact scale reference.</summary>
    public sealed class ScaleDetent
    {
        float previous,offset,latch,direction;bool locked,armed;
        public bool Holding=>locked;
        public void Reset(float input,float boundary){previous=input;offset=0;locked=false;armed=Math.Abs(input-boundary)>.000001f;}
        public float Apply(float input,float boundary,float rearmDistance)
        {
            float candidate=input-offset;
            if(!locked&&armed&&(previous-boundary)*(candidate-boundary)<=0&&Math.Abs(previous-boundary)>.000001f){direction=Math.Sign(candidate-previous);latch=boundary+offset;locked=true;}
            if(locked){float travel=(input-latch)*direction;
                if(travel<0){locked=false;armed=true;}
                else if(travel<.05f){previous=boundary;return boundary;}
                else{offset+=direction*.05f;candidate=input-offset;locked=false;armed=false;}
            }
            if(!armed&&Math.Abs(candidate-boundary)>Math.Max(.000001f,rearmDistance))armed=true;
            previous=candidate;return candidate;
        }
    }
}
