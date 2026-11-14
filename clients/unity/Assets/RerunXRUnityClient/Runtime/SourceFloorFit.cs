using System;
using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Reviewed, display-only MASt3R floor orientation, bound to exact source bytes.
    /// This is authored alignment, not measured gravity or metric reconstruction scale.</summary>
    internal sealed class SourceFloorFit
    {
        internal const string SourceSha="70b08eaa8698467549d979074f4e668363cc0d00e2d94def13a118a322972f52";
        const double ReviewedHeight=-1.4770775802575926;
        static readonly double[] ReviewedRotation={.19489384006460886,0,.008874347399049864,.98078419494969};
        static readonly double[] ReviewedView={.7071067657322372,.7071067966408575,0,-.7071067966408575,.7071067657322372,0,0,0,1,0,0,0};
        internal readonly Quaternion Rotation;
        internal readonly float FloorHeight;
        SourceFloorFit(Quaternion rotation,float floorHeight){Rotation=rotation;FloorHeight=floorHeight;}
        static double[] ReadVector(JToken token,int count)
        {
            if(!(token is JArray array)||array.Count!=count)throw new InvalidDataException("Source floor fit vector missing");
            var result=new double[count];for(int i=0;i<count;i++){if(array[i].Type!=JTokenType.Float&&array[i].Type!=JTokenType.Integer)throw new InvalidDataException("Source floor fit value is not numeric");var value=(double)array[i];if(double.IsNaN(value)||double.IsInfinity(value))throw new InvalidDataException("Source floor fit value is not finite");result[i]=value;}return result;
        }
        internal static SourceFloorFit Read(JToken token,string sourceSha)
        {
            if(token==null||token.Type==JTokenType.Null)return null;
            if(!(token is JObject value)||(int?)value["schema"]!=1||sourceSha!=SourceSha||(string)value["source_sha256"]!=sourceSha||(string)value["coordinate_frame"]!="unity_after_view_axes"||(string)value["source_view_origin"]!="/world")throw new InvalidDataException("Source floor fit binding differs");
            var q=ReadVector(value["rotation_xyzw"],4);var view=ReadVector(value["source_view_from_root"],12);double norm=0;
            for(int i=0;i<4;i++){norm+=q[i]*q[i];if(Math.Abs(q[i]-ReviewedRotation[i])>1e-7)throw new InvalidDataException("Source floor rotation differs from reviewed evidence");}
            if(Math.Abs(norm-1)>1e-7)throw new InvalidDataException("Source floor rotation is not normalized");
            for(int i=0;i<12;i++)if(Math.Abs(view[i]-ReviewedView[i])>1e-7)throw new InvalidDataException("Source floor view differs from reviewed evidence");
            if(value["floor_height"]==null||(value["floor_height"].Type!=JTokenType.Float&&value["floor_height"].Type!=JTokenType.Integer))throw new InvalidDataException("Source floor height missing");
            double h=(double)value["floor_height"];if(double.IsNaN(h)||double.IsInfinity(h)||Math.Abs(h-ReviewedHeight)>1e-7)throw new InvalidDataException("Source floor height differs from reviewed evidence");
            return new SourceFloorFit(new Quaternion((float)q[0],(float)q[1],(float)q[2],(float)q[3]),(float)h);
        }
        internal void ValidateContext(ViewContext context)
        {
            if(context==null||!context.Recorded||context.Origin!="/world"||context.Coordinates!="RDF"||context.ViewFromRoot.Length!=12)throw new InvalidDataException("Source floor fit view differs from reviewed evidence");
            for(int i=0;i<12;i++)if(Math.Abs(context.ViewFromRoot[i]-ReviewedView[i])>1e-6)throw new InvalidDataException("Source floor fit basis differs from reviewed evidence");
        }
    }
    public sealed partial class WorkspacePresenter
    {
        internal SourceFloorFit ActiveSourceFloorFit=>activeExample?.FloorFit!=null&&LocalPackageIdentity==activeExample.ManifestIdentity&&(string)localPackageStore?.Manifest.Metadata["source_sha256"]==SourceFloorFit.SourceSha?activeExample.FloorFit:null;
    }
}
