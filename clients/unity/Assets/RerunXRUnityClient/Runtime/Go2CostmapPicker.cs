using System;
using System.IO;
using System.Collections.Generic;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Analytic navigation ray against the configured DimOS costmap quad, independent of LiDAR.</summary>
    public static class Go2CostmapPicker
    {
        public readonly struct Hit
        {
            public readonly Vector3 World,Root;public readonly double[] Position;public readonly SceneEntity Entity;public readonly float Distance;
            public Hit(Vector3 world,Vector3 root,double[] position,SceneEntity entity,float distance){World=world;Root=root;Position=position;Entity=entity;Distance=distance;}
        }
        public static bool TryPick(RoboticsMeshRenderer renderer,uint view,string path,Ray ray,out Hit hit)
        {
            hit=default;return renderer!=null&&TryPickDraws(renderer.PickDraws(view),path,ray,out hit);
        }
        public static bool TryPickDraws(IEnumerable<PickDraw> draws,string path,Ray ray,out Hit hit)
        {
            hit=default;if(string.IsNullOrEmpty(path))return false;float nearest=float.PositiveInfinity;
            foreach(var draw in draws)
            {
                if((string)draw.Entity.Parameters["entity_path"]!=path||draw.Kind!=PickPrimitiveKind.Mesh||draw.Mesh==null||draw.Texture==null)continue;
                // OccupancyGrid.to_rerun emits exactly four corners and two triangles.
                var tile=draw.Mesh;if(tile.Vertices!=4||tile.Indices!=6)continue;
                var vertices=new Vector3[4];using(var reader=new BinaryReader(new MemoryStream(tile.Frame,false))){reader.BaseStream.Position=BinaryHeader.Size+8;for(int i=0;i<4;i++)vertices[i]=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());}
                var matrix=draw.Scene*draw.RootFromGeometry;if(Mathf.Abs(matrix.determinant)<1e-12f)continue;
                for(int i=0;i<4;i++)vertices[i]=matrix.MultiplyPoint3x4(vertices[i]);
                if(!TryQuad(ray,vertices,out var world,out var distance)||distance>=nearest)continue;
                var root=draw.Scene.inverse.MultiplyPoint3x4(world);var context=ViewContext.Read(draw.Entity.Parameters);var p=RoboticsMeshRenderer.Matrix(context.ViewFromRoot).MultiplyPoint3x4(root);
                nearest=distance;hit=new Hit(world,root,new[]{(double)p.x,p.y,p.z},draw.Entity,distance);
            }
            return !float.IsPositiveInfinity(nearest);
        }
        public static bool TryQuad(Ray ray,Vector3[] corners,out Vector3 point,out float distance)
        {
            point=default;distance=0;if(corners==null||corners.Length!=4||ray.direction.sqrMagnitude<1e-12f)return false;
            if(Triangle(ray,corners[0],corners[1],corners[2],out distance)||Triangle(ray,corners[0],corners[2],corners[3],out distance)){point=ray.GetPoint(distance);return true;}return false;
        }
        static bool Triangle(Ray ray,Vector3 a,Vector3 b,Vector3 c,out float distance)
        {
            distance=0;var e1=b-a;var e2=c-a;var h=Vector3.Cross(ray.direction,e2);var determinant=Vector3.Dot(e1,h);if(Mathf.Abs(determinant)<1e-9f)return false;
            var s=ray.origin-a;var u=Vector3.Dot(s,h)/determinant;if(u<0||u>1)return false;var q=Vector3.Cross(s,e1);var v=Vector3.Dot(ray.direction,q)/determinant;if(v<0||u+v>1)return false;distance=Vector3.Dot(e2,q)/determinant;return distance>=0&&!float.IsNaN(distance)&&!float.IsInfinity(distance);
        }
    }
}
