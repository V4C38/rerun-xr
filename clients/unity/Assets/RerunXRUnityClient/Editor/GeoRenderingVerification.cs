using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Reads production UI pixels using independent NOAA coordinates and Mercator equations.</summary>
    public static class GeoRenderingVerification
    {
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Geo GPU: "+message);}
        // Independent oracle deliberately does not call GeoProjection or GeoGeometry.
        public static double[] Project(double[] center,double zoom,double latitude,double longitude)
        {
            double Mercator(double lat){double p=Math.Max(-85.0511287798066,Math.Min(85.0511287798066,lat))*Math.PI/180;return Math.Log(Math.Tan(Math.PI/4+p/2));}
            double delta=longitude-center[1];delta-=360*Math.Floor((delta+180)/360);double scale=256*Math.Pow(2,zoom);
            return new[]{delta/360*scale,(Mercator(latitude)-Mercator(center[0]))/(2*Math.PI)*scale};
        }
        public static int OriginalPoints(GeoMapPanelRenderer panel,JArray rows,string path)
        {
            Need(panel.Data!=null&&panel.Data.Features.Length==rows.Count&&panel.Data.Features.All(f=>f.Kind=="points"),"original archive must be the only visible source for the pixel proof");
            foreach(var feature in panel.Data.Features){var original=rows[(int)feature.Instance];for(int axis=0;axis<2;axis++){var bits=BitConverter.ToString(BitConverter.GetBytes(feature.LatLon[0][axis])).Replace("-","").ToLowerInvariant();Need(bits==(string)original["latlon_f64_bits"][axis],"original geographic bits changed before GPU");}}
            return Capture(panel,path,(camera,image)=>{
                int reads=0;var source=panel.Data.Features;var positions=source.Select(f=>Project(panel.Center,panel.Zoom,(double)rows[(int)f.Instance]["latlon"][0],(double)rows[(int)f.Instance]["latlon"][1])).ToArray();
                for(int i=0;i<source.Length;i++){
                    var p=positions[i];if(Math.Abs(p[0])>316||Math.Abs(p[1])>156)continue;
                    var screen=camera.WorldToScreenPoint(panel.transform.TransformPoint(new Vector3((float)p[0],(float)p[1]-10,0)));int x=Mathf.RoundToInt(screen.x),y=Mathf.RoundToInt(screen.y);if(x<1||x>=719||y<1||y>=459)continue;
                    var local=panel.transform.InverseTransformPoint(camera.ScreenToWorldPoint(new Vector3(x+.5f,y+.5f,screen.z)));int covering=-1;bool edge=false;
                    for(int j=0;j<source.Length;j++){double dx=local.x-positions[j][0],dy=local.y+10-positions[j][1],d=Math.Sqrt(dx*dx+dy*dy);if(d<2.0)covering=j;else if(d<4.0)edge=true;}
                    if(covering<0||edge)continue;var rgba=rows[(int)source[covering].Instance]["rgba"].Values<byte>().ToArray();var expected=new Color(rgba[0]/255f,rgba[1]/255f,rgba[2]/255f,1).linear;var actual=image.GetPixel(x,y);
                    Need(Math.Abs(actual.r-expected.r)<.035&&Math.Abs(actual.g-expected.g)<.035&&Math.Abs(actual.b-expected.b)<.035,"original source-colored point pixel differs at source "+i+": "+actual+" vs "+expected);reads++;
                }
                Need(reads>=6&&panel.GeometryVertices>=rows.Count*4,"original NOAA source points have insufficient production GPU pixels");return reads;
            });
        }
        public static int OfflineBackground(GeoMapPanelRenderer panel,string path)
        {
            Need(panel.VisibleTiles>0&&panel.Data.Provider.Contains("Natural Earth"),"licensed offline tiles not resident");
            return Capture(panel,path,(camera,image)=>{
                int reads=0;foreach(var sample in new[]{new[]{35.0,-85.0,74.0,87.0,101.0},new[]{25.0,-65.0,20.0,31.0,49.0}}){var p=Project(panel.Center,panel.Zoom,sample[0],sample[1]);if(Math.Abs(p[0])>310||Math.Abs(p[1])>150)continue;var screen=camera.WorldToScreenPoint(panel.transform.TransformPoint(new Vector3((float)p[0],(float)p[1]-10,0)));var color=image.GetPixel(Mathf.RoundToInt(screen.x),Mathf.RoundToInt(screen.y));var expected=new Color((float)sample[2]/255,(float)sample[3]/255,(float)sample[4]/255,1).linear;Need(Math.Abs(color.r-expected.r)<.02&&Math.Abs(color.g-expected.g)<.02&&Math.Abs(color.b-expected.b)<.02,"original-derived land/ocean tile pixel differs at "+sample[0]+","+sample[1]+": actual "+color+" expected "+expected+" screen "+screen);reads++;}Need(reads==2,"both independent geographic tile samples must be on-screen");return reads;
            });
        }
        /// <summary>Explicit synthetic supplements for pathological projection cases; never recording evidence.</summary>
        public static int ProjectionSupplements(GeoMapPanelRenderer panel,string directory)
        {
            var original=panel.Data;var title=panel.Chrome.Title.text;int reads=0;
            GeoPanel Case(double[] center,double zoom,GeoPanel.Feature feature)=>new GeoPanel{ViewId=original.ViewId,FeatureRevision=original.FeatureRevision+1,ViewportRevision=1,ControlId=original.ControlId,Store=original.Store,Timeline=original.Timeline,Center=center,DefaultCenter=center,Zoom=zoom,DefaultZoom=zoom,RequestedProvider="OpenStreetMap",Provider="Synthetic projection supplement",Attribution="Synthetic regression fixture; no network",Features=new[]{feature},Tiles=Array.Empty<GeoPanel.Tile>()};
            GeoPanel.Feature Feature(string kind,double[][] positions,float radius)=>new GeoPanel.Feature{EntityIndex=0,Kind=kind,LatLon=positions,Color=new byte[]{255,0,255,255},Radius=radius,SourceRowId="row_00000000000000000000000000000001"};
            int Pixel(GeoPanel data,string name,double x,double y,bool ink)
            {
                panel.Apply(data,"Synthetic projection supplement");return Capture(panel,Path.Combine(directory,name+".png"),(camera,image)=>{var screen=camera.WorldToScreenPoint(panel.transform.TransformPoint(new Vector3((float)x,(float)y-10,0)));var actual=image.GetPixel(Mathf.RoundToInt(screen.x),Mathf.RoundToInt(screen.y));bool magenta=actual.r>.7&&actual.b>.7&&actual.g<.08;Need(magenta==ink,"projection supplement "+name+" differs from independent analytic coverage: "+actual);return 1;});
            }
            try
            {
                var line=Feature("line",new[]{new[]{0.0,179.9},new[]{0.0,-179.9}},-3);
                reads+=Pixel(Case(new[]{0.0,0.0},3,line),"dateline-no-greenwich",0,0,false);
                reads+=Pixel(Case(new[]{0.0,-180.0},10,line),"dateline-short-crossing",0,0,true);
                var center=new[]{55.1234567890123,12.9876543210987};double longitude=center[1]+20.25*360/(256*Math.Pow(2,19));
                var precise=Feature("points",new[]{new[]{center[0],longitude}},-4);var location=Project(center,19,center[0],longitude);
                Need(Math.Abs(location[0]-20.25)<1e-6,"independent high-zoom source construction");reads+=Pixel(Case(center,19,precise),"high-zoom-f64-local",location[0],0,true);reads+=Pixel(Case(center,19,precise),"high-zoom-no-f32-shift",0,0,false);
                var pole=Case(new[]{85.0511287798066,0.0},10,Feature("points",new[]{new[]{90.0,0.0}},-5));pole.MercatorClamped=1;reads+=Pixel(pole,"finite-pole-clamp",0,0,true);
                double farLongitude=50000000.0*360/(256*Math.Pow(2,19));var far=Case(new[]{0.0,0.0},19,Feature("points",new[]{new[]{0.0,farLongitude}},-50000000));
                reads+=Pixel(far,"far-circle-inside",20,0,true);reads+=Pixel(far,"far-circle-outside",-20,0,false);
                var shader=panel.GetComponentsInChildren<GeoFeatureGraphic>(true).Select(g=>g.material?.shader).FirstOrDefault(v=>v!=null);Need(shader!=null,"production map shader missing");
                var holder=new GameObject("Bounded map pool regression");try{using(var pool=new GeoFeatureBatchPool(holder.transform,shader)){var leased=Enumerable.Range(0,64).Select(_=>pool.Rent(holder.transform)).ToArray();bool rejected=false;try{pool.Rent(holder.transform);}catch(InvalidOperationException){rejected=true;}Need(rejected&&pool.Allocated==64&&pool.Leased==64,"global map pool admission is not atomic");foreach(var graphic in leased)pool.Return(graphic);Need(pool.Leased==0,"returned map geometry remains leased");for(int i=0;i<64;i++)pool.Rent(holder.transform);Need(pool.Allocated==64&&pool.Leased==64,"map pool grew instead of reusing retired batches");}}finally{UnityEngine.Object.DestroyImmediate(holder);}
                return reads;
            }
            finally{panel.Apply(original,title);}
        }
        public static int Capture(GeoMapPanelRenderer panel,string path,Func<Camera,Texture2D,int> verify)
        {
            var root=new GameObject("Geo pixel proof camera");var camera=root.AddComponent<Camera>();camera.transform.SetPositionAndRotation(panel.transform.position-panel.transform.forward*.7f,panel.transform.rotation);camera.orthographic=true;camera.orthographicSize=230*panel.transform.lossyScale.y;camera.aspect=720f/460;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;
            var layers=panel.GetComponentsInChildren<Transform>(true).ToDictionary(t=>t,t=>t.gameObject.layer);foreach(var t in layers.Keys)t.gameObject.layer=29;camera.cullingMask=1<<29;
            var target=new RenderTexture(720,460,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;Texture2D image=null;
            try{Canvas.ForceUpdateCanvases();camera.Render();var previous=RenderTexture.active;try{RenderTexture.active=target;image=new Texture2D(720,460,TextureFormat.RGBA32,false,true);image.ReadPixels(new Rect(0,0,720,460),0,0);image.Apply();}finally{RenderTexture.active=previous;}Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllBytes(path,image.EncodeToPNG());return verify(camera,image);}
            finally{if(image!=null)UnityEngine.Object.DestroyImmediate(image);foreach(var entry in layers)if(entry.Key!=null)entry.Key.gameObject.layer=entry.Value;camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(root);}
        }
    }
}
