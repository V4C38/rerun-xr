using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation
{
    /// <summary>Calibrated raster layers share decoded textures; no composite render target.</summary>
    public sealed class ImageRasterPlanes:IDisposable
    {
        sealed class Plane{public GameObject Root;public Mesh Mesh;public MeshRenderer Renderer;public MaterialPropertyBlock Properties=new MaterialPropertyBlock();public readonly Vector3[] Vertices=new Vector3[4];}
        Material opaqueMaterial,opaqueSource;
        readonly List<Plane> planes=new List<Plane>();
        readonly Vector3[] source=new Vector3[4];
        static readonly int[] Triangles={0,1,2,0,2,3};
        static readonly Vector2[] Uv={Vector2.zero,Vector2.right,Vector2.one,Vector2.up};
        public MeshRenderer PrimaryRenderer{get;private set;}
        public Texture PrimaryTexture{get;private set;}
        public int VisibleCount{get;private set;}
        public void Hide(){foreach(var plane in planes)plane.Renderer.enabled=false;VisibleCount=0;PrimaryRenderer=null;PrimaryTexture=null;}
        public void Apply(SceneEntity entity,ImageComposition composition,ImagePanelRenderer images,PointRenderer points,Material material,bool visible,float opacity,Func<float,int> order)
        {
            if(opaqueSource!=material){if(opaqueMaterial!=null)UnityEngine.Object.Destroy(opaqueMaterial);opaqueSource=material;opaqueMaterial=new Material(material){name="Opaque calibrated camera",renderQueue=2450};opaqueMaterial.SetFloat("_ZWrite",1);}
            Hide();if(!visible||composition.OverlayOnly||points==null||entity.Parameters["image_plane"] is not JArray corners||corners.Count!=4)return;
            var kind=(string)entity.Parameters["source_kind"]??"Image";var primary=composition.Rasters.First(layer=>layer.BlobId==entity.blob_ids[0]&&layer.SourceKind==kind);for(int i=0;i<4;i++)source[i]=new Vector3((float)corners[i][0],(float)corners[i][1],(float)corners[i][2]);
            var horizontal=(source[1]-source[0])/primary.SourceResolution[0];var vertical=(source[3]-source[0])/primary.SourceResolution[1];var matrix=points.transform.worldToLocalMatrix*points.SceneMatrixFor(entity.view_id);
            while(planes.Count<composition.Rasters.Length){var root=new GameObject("Calibrated immutable image layer",typeof(MeshFilter),typeof(MeshRenderer));root.transform.SetParent(points.transform,false);var mesh=new Mesh{name="Calibrated image layer"};mesh.MarkDynamic();mesh.vertices=new Vector3[4];mesh.uv=Uv;mesh.triangles=Triangles;root.GetComponent<MeshFilter>().sharedMesh=mesh;var renderer=root.GetComponent<MeshRenderer>();renderer.sharedMaterial=material;renderer.shadowCastingMode=ShadowCastingMode.Off;renderer.receiveShadows=false;planes.Add(new Plane{Root=root,Mesh=mesh,Renderer=renderer});}
            for(int index=0;index<composition.Rasters.Length;index++)
            {
                var layer=composition.Rasters[index];var resource=images.Get(layer.BlobId);if(resource==null)continue;var plane=planes[index];var drawMaterial=resource.IsOpaque&&opacity*layer.Opacity>=.999f?opaqueMaterial:material;plane.Renderer.sharedMaterial=drawMaterial;var width=layer.SourceResolution[0];var height=layer.SourceResolution[1];var endX=horizontal*width;var endY=vertical*height;plane.Vertices[0]=matrix.MultiplyPoint3x4(source[0]);plane.Vertices[1]=matrix.MultiplyPoint3x4(source[0]+endX);plane.Vertices[2]=matrix.MultiplyPoint3x4(source[0]+endX+endY);plane.Vertices[3]=matrix.MultiplyPoint3x4(source[0]+endY);
                plane.Mesh.vertices=plane.Vertices;plane.Mesh.RecalculateBounds();plane.Properties.SetTexture("_MainTex",resource.Texture);plane.Properties.SetFloat("_Opacity",opacity*layer.Opacity);plane.Properties.SetInteger("_Filter",layer.Filter);plane.Properties.SetInteger("_MinFilter",layer.MinFilter);points.BindCircleClip(plane.Properties);plane.Renderer.SetPropertyBlock(plane.Properties);plane.Renderer.sortingOrder=order(layer.DrawOrder);plane.Renderer.enabled=points.SpatialViews?.Offscreen!=true;
                if(points.SpatialViews?.Offscreen==true)Graphics.RenderMesh(new RenderParams(drawMaterial){camera=points.RenderCamera,layer=points.DrawLayer,matProps=plane.Properties,worldBounds=new Bounds(Vector3.zero,Vector3.one*100000),shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false},plane.Mesh,0,points.transform.localToWorldMatrix);VisibleCount++;
                if(ReferenceEquals(layer,primary)){PrimaryRenderer=plane.Renderer;PrimaryTexture=resource.Texture;}
            }
        }
        public void Dispose(){if(opaqueMaterial!=null)UnityEngine.Object.Destroy(opaqueMaterial);opaqueMaterial=null;opaqueSource=null;foreach(var plane in planes){UnityEngine.Object.Destroy(plane.Root);UnityEngine.Object.Destroy(plane.Mesh);}planes.Clear();}
    }
}
