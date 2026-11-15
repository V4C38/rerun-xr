"""The recording witness must observe rendered composed pixels, not decoded readiness."""
import unittest
from test_connection_dialog_completion import method, RUNTIME
from csharp_harness import execute

class RecordedRasterWitnessTests(unittest.TestCase):
    def test_production_raster_witness_rejects_hidden_stale_and_unmeshed_pixels(self):
        body=method(RUNTIME/'ImageLayerPresenter.cs','public bool RasterPresented(')
        source=r'''
using System;using System.Linq;using System.Collections.Generic;
class Texture {}
class Mesh {public int vertexCount;}
class Canvas {public bool isActiveAndEnabled=true;}
class Renderer {public bool cull;public float Alpha=1;public int Vertices=4;public float GetInheritedAlpha()=>Alpha;public Mesh GetMesh()=>new Mesh{vertexCount=Vertices};}
class FilteredImageGraphic {public bool isActiveAndEnabled=true;public Texture texture;public Canvas canvas=new Canvas();public Renderer canvasRenderer=new Renderer();}
class Layer {public ulong BlobId;}
class Composition {public Layer[] Rasters;}
class Presenter {
 public Composition shownComposition;public List<FilteredImageGraphic> rasters=new List<FilteredImageGraphic>();
 /*WITNESS*/
}
class Program {
 static void Need(bool value,string reason){if(!value)throw new Exception(reason);}
 static void Main(){
  var texture=new Texture();var graphic=new FilteredImageGraphic{texture=texture};var p=new Presenter();p.rasters.Add(graphic);
  Need(!p.RasterPresented(1,texture),"no composition accepted");p.shownComposition=new Composition{Rasters=new[]{new Layer{BlobId=1}}};
  Need(p.RasterPresented(1,texture),"rendered original texture rejected");
  Need(!p.RasterPresented(2,texture)&&!p.RasterPresented(1,new Texture()),"stale blob or unrelated texture accepted");
  graphic.isActiveAndEnabled=false;Need(!p.RasterPresented(1,texture),"inactive graphic accepted");graphic.isActiveAndEnabled=true;
  graphic.canvas.isActiveAndEnabled=false;Need(!p.RasterPresented(1,texture),"hidden canvas accepted");graphic.canvas.isActiveAndEnabled=true;
  graphic.canvasRenderer.cull=true;Need(!p.RasterPresented(1,texture),"culled pixels accepted");graphic.canvasRenderer.cull=false;
  graphic.canvasRenderer.Alpha=.2f;Need(!p.RasterPresented(1,texture),"fading pixels accepted");graphic.canvasRenderer.Alpha=1;
  graphic.canvasRenderer.Vertices=0;Need(!p.RasterPresented(1,texture),"decode-only pixels accepted without canvas mesh");
  graphic.canvasRenderer.Vertices=4;Need(p.RasterPresented(1,texture),"actual populated canvas mesh not accepted");
  Console.WriteLine("PASS production composed raster GPU witness: source blob, exact texture, active canvas, alpha, culling and populated mesh");
 }
}
'''
        execute(source.replace('/*WITNESS*/',body))
