#if UNITY_EDITOR
using System;
using System.IO;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Visible world-space boundaries through production shader families.</summary>
    public static class WorkspaceCircleRenderingVerification
    {
        const int Size=192,Layer=28;
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException("Workspace circle pixels: "+message);}
        public static void Run(){try{Verify();EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
        public static void Verify()
        {
            var cameraRoot=new GameObject("Circle clipping pixel camera",typeof(Camera));var camera=cameraRoot.GetComponent<Camera>();camera.enabled=false;camera.cullingMask=1<<Layer;camera.transform.position=new Vector3(0,0,-1);camera.aspect=1;camera.fieldOfView=60;camera.orthographicSize=.75f;camera.nearClipPlane=.01f;camera.farClipPlane=10;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;
            var target=new RenderTexture(Size,Size,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var pixels=new Texture2D(Size,Size,TextureFormat.RGBA32,false,true);
            var mesh=new Mesh{name="Circle-crossing source quad"};var vertices=new[]{new Vector3(-.6f,-.5f,0),new Vector3(.6f,-.5f,0),new Vector3(.6f,.5f,0),new Vector3(-.6f,.5f,0)};var triangles=new[]{0,2,1,0,3,2};mesh.vertices=vertices;mesh.triangles=triangles;mesh.normals=new[]{Vector3.back,Vector3.back,Vector3.back,Vector3.back};mesh.uv=new[]{Vector2.zero,Vector2.right,Vector2.one,Vector2.up};mesh.colors32=new[]{new Color32(255,255,255,255),new Color32(255,255,255,255),new Color32(255,255,255,255),new Color32(255,255,255,255)};
            var bytes=new byte[8+4*16+6*4];Put(bytes,0,4u);Put(bytes,4,6u);for(int i=0;i<4;i++){Put(bytes,8+i*12,vertices[i].x);Put(bytes,12+i*12,vertices[i].y);Put(bytes,16+i*12,vertices[i].z);Put(bytes,8+4*12+i*4,0xffff0000u);}for(int i=0;i<triangles.Length;i++)Put(bytes,8+4*16+i*4,(uint)triangles[i]);var words=new uint[bytes.Length/4];Buffer.BlockCopy(bytes,0,words,0,bytes.Length);var buffer=new GraphicsBuffer(GraphicsBuffer.Target.Raw,words.Length,4);buffer.SetData(words);
            var allocations=new List<GraphicsBuffer>{buffer};
            var arenaBytes=new byte[262192];Put(arenaBytes,8,.5f);Put(arenaBytes,36,1u);Put(arenaBytes,44,.6f);Put(arenaBytes,56,0xffff0000u);var arena=Raw(arenaBytes);
            var depthBytes=new byte[8];Put(depthBytes,0,0x00010001u);Put(depthBytes,4,1f);var depth=Raw(depthBytes);
            var positiveDepthPixels=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,4);positiveDepthPixels.SetData(new uint[]{0});allocations.Add(positiveDepthPixels);
            var lineBytes=new byte[76];Put(lineBytes,0,1u);Put(lineBytes,4,4u);Put(lineBytes,12,.04f);Put(lineBytes,20,4u);var linePoints=new[]{new Vector3(-.6f,0,0),new Vector3(.6f,0,0),new Vector3(.6f,.3f,0),new Vector3(-.6f,.3f,0)};for(int i=0;i<4;i++){Put(lineBytes,24+i*12,linePoints[i].x);Put(lineBytes,28+i*12,linePoints[i].y);}Put(lineBytes,72,0xffff0000u);var line=Raw(lineBytes);
            var splatBytes=new byte[24];ushort sigma=Mathf.FloatToHalf(.6f);for(int i=0;i<3;i++){splatBytes[8+i*2]=(byte)sigma;splatBytes[9+i*2]=(byte)(sigma>>8);}Put(splatBytes,16,(3u<<30)|512u|(512u<<10)|(512u<<20));Put(splatBytes,20,0xffff0000u);var splat=Raw(splatBytes);
            var directory=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,64);directory.SetData(new[]{new SplatResidency.TileDirectory{Count=1,Quantization=Vector4.one}});allocations.Add(directory);
            var affines=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,128);affines.SetData(new[]{new SplatResidency.Affine{WorldFromObject=Matrix4x4.identity,ObjectFromWorld=Matrix4x4.identity}});allocations.Add(affines);
            var sorted=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,8);sorted.SetData(new[]{Vector2Int.zero});allocations.Add(sorted);
            var arguments=new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments,1,16);arguments.SetData(new uint[]{6,1,0,0});allocations.Add(arguments);
            var block=new MaterialPropertyBlock();var before=RenderTexture.active;int checks=0;
            var output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS")??Path.GetTempPath(),"ui-audit","circle-clipping");Directory.CreateDirectory(output);
            try{
                foreach(string shaderCase in new[]{"RerunXR/WorkspaceDataStroke","RerunXR/ImagePlane","RerunXR/Instances","RerunXR/Meshes","RerunXR/MeshesOpaque","RerunXR/Voxels","RerunXR/GridMap","RerunXR/Points","RerunXR/Depth","RerunXR/Lines","RerunXR/Splats","RerunXR/VideoYuv","RerunXR/TutorialMaskMesh","RerunXR/TutorialMaskPoints"}){
                    bool maskMesh=shaderCase.EndsWith("TutorialMaskMesh"),maskPoints=shaderCase.EndsWith("TutorialMaskPoints");
                    string shaderName=maskMesh||maskPoints?"RerunXR/TutorialMask":shaderCase;
                    var shader=Shader.Find(shaderName);Need(shader!=null,"missing production shader "+shaderName);var material=new Material(shader);
                    try{
                        material.SetColor("_Color",Color.blue);material.SetColor("_MeshFactor",Color.white);material.SetInteger("_MeshFaceMode",1);
                        foreach(bool orthographic in new[]{true,false})foreach(bool reflected in new[]{false,true})foreach(int viewpoint in new[]{-1,0,1})foreach(int eye in new[]{-1,1})foreach(bool croppedViewport in shaderName=="RerunXR/Points"||shaderName=="RerunXR/Lines"||shaderName=="RerunXR/Splats"?new[]{false,true}:new[]{false}){
                            // Explicit eye offsets exercise both inverse view-projection matrices
                            // from three review viewpoints without requiring an XR runtime.
                            camera.transform.position=new Vector3(viewpoint*.3f+eye*.032f,0,-1);camera.transform.LookAt(Vector3.forward,Vector3.up);
                            camera.rect=croppedViewport?new Rect(.17f,.11f,.68f,.77f):new Rect(0,0,1,1);camera.aspect=1;
                            camera.orthographic=orthographic;camera.ResetProjectionMatrix();
                            if(!orthographic){var projection=camera.projectionMatrix;projection.m02+=eye*.17f;projection.m12+=viewpoint*.08f;camera.projectionMatrix=projection;}
                            var matrix=Matrix4x4.TRS(Vector3.forward,Quaternion.identity,new Vector3(reflected?-1:1,1,1));if(reflected){matrix.m01=.2f;matrix.m10=.1f;}
                            block.Clear();block.SetFloat("_Opacity",1);block.SetMatrix("_Scene",matrix);block.SetBuffer("_Mesh",buffer);block.SetBuffer("_Poses",buffer);block.SetInteger("_PoseEnabled",0);block.SetInteger("_MeshFlags",0);block.SetInteger("_MeshFaceMode",1);block.SetVector("_MeshFactor",Vector4.one);block.SetVector("_InstanceColor",new Vector4(.1f,.3f,1,1));block.SetFloat("_CapsuleDimensions",0);block.SetTexture("_MainTex",Texture2D.whiteTexture);block.SetTexture("_MeshTexture",Texture2D.whiteTexture);block.SetVector("_TextureSize",new Vector4(1,1,0,0));block.SetVector("_UvRect",new Vector4(0,0,1,1));block.SetInteger("_FilterMin",1);block.SetInteger("_FilterMag",1);block.SetFloat("_DrawOrder",0);
                            block.SetBuffer("_Arena",arena);block.SetInteger("_EyeInstances",1);block.SetInteger("_PoseCount",0);block.SetFloat("_Highlight",0);
                            block.SetBuffer("_Depth",depth);block.SetBuffer("_PositivePixels",positiveDepthPixels);block.SetInteger("_PositiveCount",1);block.SetInteger("_DepthDataType",34);block.SetInteger("_DepthValuesOffset",4);block.SetInteger("_DepthIndicesOffset",-1);block.SetFloat("_DepthMeter",1);block.SetInteger("_ScalarExponent",0);block.SetMatrix("_CameraToRoot",Matrix4x4.Translate(Vector3.back));block.SetVector("_Intrinsics",new Vector4(1,1,0,0));block.SetVector("_Sample",new Vector4(0,0,1,0));block.SetVector("_SourceSize",new Vector4(1,1,0,0));block.SetInteger("_Samples",1);block.SetFloat("_Fill",.6f);block.SetFloat("_Registered",1);if(shaderName.EndsWith("Depth"))block.SetTexture("_Color",Texture2D.whiteTexture);block.SetVector("_DepthRange",new Vector4(0,2,0,0));
                            block.SetBuffer("_Lines",line);block.SetFloat("_RadiusScale",1);block.SetInteger("_AxisArrows",0);
                            block.SetBuffer("_SplatRaw",splat);block.SetBuffer("_SplatTiles",directory);block.SetBuffer("_SplatAffines",affines);block.SetBuffer("_SplatSorted",sorted);block.SetInteger("_SplatSourceCount",1);block.SetInteger("_SplatTileCount",1);block.SetInteger("_SplatCount",1);block.SetMatrix("_SceneFromSource",matrix);block.SetMatrix("_SourceFromScene",matrix.inverse);
                            block.SetTexture("_UvTex",Texture2D.grayTexture);block.SetInteger("_FullRange",1);block.SetInteger("_Matrix",1);block.SetInteger("unity_GUIZTestMode",4);
                            for(int i=0;i<4;i++)block.SetVector("_P"+i,new Vector4(vertices[i].x,vertices[i].y,0,1));
                            if(maskMesh||maskPoints){
                                block.SetBuffer("_Geometry",maskPoints?arena:buffer);block.SetInteger("_Kind",maskPoints?0:1);block.SetInteger("_Offset",0);
                                block.SetInteger("_IndicesOffset",8+4*16);block.SetInteger("_HasTexture",0);block.SetFloat("_Radius",.6f);
                                block.SetMatrix("_ViewProjection",GL.GetGPUProjectionMatrix(camera.projectionMatrix,true)*camera.worldToCameraMatrix);block.SetMatrix("_InverseView",camera.worldToCameraMatrix.inverse);
                                if(maskPoints)block.SetMatrix("_Scene",matrix*Matrix4x4.Translate(Vector3.back*.5f));
                            }
                            // Probe the same source locations after each affine transform;
                            // a fixed world probe can fall on the edge of a sheared thin line.
                            var inside=matrix.MultiplyPoint3x4(Vector3.zero);var outside=matrix.MultiplyPoint3x4(new Vector3(.4f,0,0));var high=matrix.MultiplyPoint3x4(new Vector3(0,.3f,0));
                            string viewSuffix="-view"+viewpoint+"-eye"+eye+(croppedViewport?"-offset-viewport":"");
                            string caseName=shaderCase+viewSuffix+(orthographic?" orthographic":" perspective")+(reflected?" reflected/sheared":" regular");
                            WorkspaceCircleClipBinding.Bind(block,WorkspaceCircleClipSnapshot.Disabled);Draw();Need(Lit(outside),caseName+" baseline primitive did not render");
                            WorkspaceCircleClipBinding.Bind(block,new WorkspaceCircleClipSnapshot(Vector3.forward,Vector3.up,.3f,true,1));Draw();Need(Lit(inside),caseName+" clipped its inside fragment");Need(Lit(high),caseName+" incorrectly capped vertical data");Need(!Lit(outside),caseName+" leaked an outside fragment");
                            WorkspaceCircleClipBinding.Bind(block,new WorkspaceCircleClipSnapshot(Vector3.forward+Vector3.up*.15f,Vector3.up,.3f,true,3,true));Draw();Need(!Lit(inside),caseName+" leaked below an enabled source floor");Need(Lit(high),caseName+" clipped data above an enabled source floor");
                            WorkspaceCircleClipBinding.Bind(block,new WorkspaceCircleClipSnapshot(Vector3.forward,Vector3.up,.3f,true,4));Draw();
                            File.WriteAllBytes(Path.Combine(output,shaderCase.Substring(shaderCase.LastIndexOf('/')+1)+(orthographic?"-ortho":"-perspective")+(reflected?"-reflected":"")+viewSuffix+".png"),pixels.EncodeToPNG());
                            WorkspaceCircleClipBinding.Bind(block,new WorkspaceCircleClipSnapshot(Vector3.forward,Vector3.up,.65f,true,2));Draw();Need(Lit(outside),caseName+" retained a stale small circle");
                            WorkspaceCircleClipBinding.Bind(block,WorkspaceCircleClipSnapshot.Disabled);Draw();Need(Lit(outside),caseName+" retained tabletop clipping in an unclipped view");checks+=5;
                            if(!maskPoints&&(shaderName.EndsWith("Points")||shaderName.EndsWith("Depth"))){
                                var circle=new WorkspaceCircleClipSnapshot(Vector3.forward,Vector3.up,.3f,true,3);
                                var crossing=matrix*Matrix4x4.Translate(Vector3.right*.5f);block.SetMatrix("_Scene",crossing);WorkspaceCircleClipBinding.Bind(block,circle);Draw();
                                var sourceCenter=shaderName.EndsWith("Points")?new Vector3(0,0,.5f):Vector3.zero;
                                Need(!circle.ContainsWorldPoint(crossing.MultiplyPoint3x4(sourceCenter))&&Lit(inside),caseName+" culled a crossing footprint because its center was outside");
                                var away=matrix*Matrix4x4.Translate(Vector3.right*(shaderName.EndsWith("Points")?.8f:.95f));block.SetMatrix("_Scene",away);WorkspaceCircleClipBinding.Bind(block,WorkspaceCircleClipSnapshot.Disabled);Draw();Need(Lit(outside),caseName+" wholly-outside baseline footprint was not visible");
                                WorkspaceCircleClipBinding.Bind(block,circle);Draw();foreach(var color in pixels.GetPixels32())Need(color.r<26&&color.g<26&&color.b<26,caseName+" retained a wholly-outside footprint");checks+=3;
                            }
                            void Draw(){RenderTexture.active=target;GL.Clear(true,true,Color.black);RenderTexture.active=before;var render=new RenderParams(material){camera=camera,layer=Layer,matProps=block,worldBounds=new Bounds(Vector3.forward,Vector3.one*4),shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false};if(maskMesh||maskPoints)Graphics.RenderPrimitives(render,MeshTopology.Triangles,6);else if(shaderName.EndsWith("Points")||shaderName.EndsWith("Depth"))Graphics.RenderPrimitivesIndirect(render,MeshTopology.Triangles,arguments,1);else if(shaderName.EndsWith("Lines"))Graphics.RenderPrimitives(render,MeshTopology.Triangles,63);else if(shaderName.EndsWith("Meshes")||shaderName.EndsWith("MeshesOpaque")||shaderName.EndsWith("Voxels")||shaderName.EndsWith("GridMap")||shaderName.EndsWith("Splats"))Graphics.RenderPrimitives(render,MeshTopology.Triangles,6);else Graphics.RenderMesh(render,mesh,0,matrix);camera.Render();RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,Size,Size),0,0);pixels.Apply();RenderTexture.active=before;}
                        }
                    }finally{UnityEngine.Object.DestroyImmediate(material);}
                }
                Debug.Log("RERUN_XR_CIRCLE_FRAGMENT_PASS shader_cases=14 camera_modes=2 affine_variants=2 viewpoints=3 eye_offsets=2 checks="+checks+" crossing primitives, asymmetric projections, offset non-square viewports, vertical extrusion, resize and unclipped views");
            }finally{RenderTexture.active=before;camera.targetTexture=null;target.Release();foreach(var allocation in allocations)allocation.Dispose();foreach(var item in new UnityEngine.Object[]{cameraRoot,target,pixels,mesh})UnityEngine.Object.DestroyImmediate(item);}
            GraphicsBuffer Raw(byte[] data){var values=new uint[(data.Length+3)/4];Buffer.BlockCopy(data,0,values,0,data.Length);var result=new GraphicsBuffer(GraphicsBuffer.Target.Raw,values.Length,4);result.SetData(values);allocations.Add(result);return result;}
            bool Lit(Vector3 world){var position=camera.WorldToScreenPoint(world);var color=pixels.GetPixel(Mathf.Clamp((int)position.x,0,Size-1),Mathf.Clamp((int)position.y,0,Size-1));return Mathf.Max(color.r,Mathf.Max(color.g,color.b))>.1f;}
        }
        static void Put(byte[] bytes,int offset,float value)=>Buffer.BlockCopy(BitConverter.GetBytes(value),0,bytes,offset,4);
        static void Put(byte[] bytes,int offset,uint value)=>Buffer.BlockCopy(BitConverter.GetBytes(value),0,bytes,offset,4);
    }
}
#endif
