using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed class ActionIconGraphic:MaskableGraphic
    {
        public enum Glyph {Chevron,Backspace,Monitor,Qr,Clipboard,Folder,Grid,Trash,Close,Settings,Eye,TrackTime,FitAll}
        public Glyph Shape;
        public static Glyph ForAction(string name)
        {
            if(name=="erase")return Glyph.Backspace;
            if(name=="clear")return Glyph.Trash;
            if(name.Contains("scan"))return Glyph.Qr;
            if(name.Contains("paste"))return Glyph.Clipboard;
            if(name.Contains("forget")||name.Contains("delete"))return Glyph.Trash;
            if(name.Contains("cancel"))return Glyph.Close;
            if(name.Contains("preferences")||name.Contains("reduced-motion")||name.Contains("dominant"))return Glyph.Settings;
            if(name.Contains("input-mode"))return Glyph.Eye;
            if(name.Contains("panels")||name.Contains("panel-")||name.Contains("quality"))return Glyph.Grid;
            if(name.Contains("library")||name.Contains("cache")||name.Contains("browse"))return Glyph.Folder;
            if(name.Contains("connect")||name.Contains("host")||name=="manual"||name=="relay")return Glyph.Monitor;
            return Glyph.Chevron;
        }
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();float scale=Mathf.Min(rectTransform.rect.width,rectTransform.rect.height)/28;var center=rectTransform.rect.center;
            void Line(Vector2 a,Vector2 b,float width=1.8f)
            {
                var delta=(b-a).normalized;var n=new Vector2(-delta.y,delta.x)*width*.5f;int index=mesh.currentVertCount;
                foreach(var p in new[]{a+n,b+n,b-n,a-n})mesh.AddVert(center+p*scale,color,Vector2.zero);
                mesh.AddTriangle(index,index+1,index+2);mesh.AddTriangle(index,index+2,index+3);
            }
            void Box(float x,float y,float w,float h){Line(new Vector2(x,y),new Vector2(x+w,y));Line(new Vector2(x+w,y),new Vector2(x+w,y+h));Line(new Vector2(x+w,y+h),new Vector2(x,y+h));Line(new Vector2(x,y+h),new Vector2(x,y));}
            void Circle(float radius){for(int i=0;i<24;i++){float a=i*Mathf.PI/12,b=(i+1)*Mathf.PI/12;Line(new Vector2(Mathf.Cos(a),Mathf.Sin(a))*radius,new Vector2(Mathf.Cos(b),Mathf.Sin(b))*radius);}}
            switch(Shape)
            {
                case Glyph.TrackTime:Line(new Vector2(-12,-7),new Vector2(12,-7));Line(new Vector2(2,-11),new Vector2(2,11));Line(new Vector2(-10,5),new Vector2(-4,5));Line(new Vector2(-7,8),new Vector2(-4,5));Line(new Vector2(-7,2),new Vector2(-4,5));break;
                case Glyph.FitAll:foreach(float x in new[]{-1f,1f})foreach(float y in new[]{-1f,1f}){Line(new Vector2(x*11,y*4),new Vector2(x*11,y*10));Line(new Vector2(x*11,y*10),new Vector2(x*4,y*10));}break;
                case Glyph.Backspace:Line(new Vector2(-12,0),new Vector2(-5,8));Line(new Vector2(-5,8),new Vector2(11,8));Line(new Vector2(11,8),new Vector2(11,-8));Line(new Vector2(11,-8),new Vector2(-5,-8));Line(new Vector2(-5,-8),new Vector2(-12,0));Line(new Vector2(-1,-4),new Vector2(7,4));Line(new Vector2(-1,4),new Vector2(7,-4));break;
                case Glyph.Monitor:Box(-11,-6,22,15);Line(new Vector2(0,-6),new Vector2(0,-11));Line(new Vector2(-6,-11),new Vector2(6,-11));break;
                case Glyph.Qr:Box(-11,3,8,8);Box(3,3,8,8);Box(-11,-11,8,8);Box(3,-11,3,3);Box(8,-6,3,3);break;
                case Glyph.Clipboard:Box(-8,-11,16,20);Box(-4,7,8,4);Line(new Vector2(-4,2),new Vector2(4,2));Line(new Vector2(-4,-3),new Vector2(4,-3));break;
                case Glyph.Folder:Line(new Vector2(-11,-8),new Vector2(11,-8));Line(new Vector2(11,-8),new Vector2(11,6));Line(new Vector2(11,6),new Vector2(0,6));Line(new Vector2(0,6),new Vector2(-3,10));Line(new Vector2(-3,10),new Vector2(-11,10));Line(new Vector2(-11,10),new Vector2(-11,-8));break;
                case Glyph.Grid:Box(-10,2,8,8);Box(2,2,8,8);Box(-10,-10,8,8);Box(2,-10,8,8);break;
                case Glyph.Trash:Box(-7,-10,14,17);Line(new Vector2(-11,9),new Vector2(11,9));Line(new Vector2(-3,12),new Vector2(3,12));Line(new Vector2(-3,-6),new Vector2(-3,3));Line(new Vector2(3,-6),new Vector2(3,3));break;
                case Glyph.Close:Line(new Vector2(-8,-8),new Vector2(8,8));Line(new Vector2(-8,8),new Vector2(8,-8));break;
                case Glyph.Settings:Circle(7);Circle(2);for(int i=0;i<8;i++){float a=i*Mathf.PI/4;Line(new Vector2(Mathf.Cos(a),Mathf.Sin(a))*7,new Vector2(Mathf.Cos(a),Mathf.Sin(a))*11,3);}break;
                case Glyph.Eye:Line(new Vector2(-12,0),new Vector2(-5,6));Line(new Vector2(-5,6),new Vector2(5,6));Line(new Vector2(5,6),new Vector2(12,0));Line(new Vector2(12,0),new Vector2(5,-6));Line(new Vector2(5,-6),new Vector2(-5,-6));Line(new Vector2(-5,-6),new Vector2(-12,0));Circle(3);break;
                default:Line(new Vector2(-3,7),new Vector2(4,0));Line(new Vector2(4,0),new Vector2(-3,-7));break;
            }
        }
    }
}
