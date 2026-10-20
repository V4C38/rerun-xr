using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using TMPro;
using UnityEditor;
using UnityEngine;

namespace RerunXR.Presentation.Editor
{
    public static class LabelRenderingVerification
    {
        static void Require(bool condition,string detail){if(!condition)throw new InvalidOperationException("Labels: "+detail);}
        static void Present(LabelPresenter labels)=>typeof(LabelPresenter).GetMethod("Present",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(labels,null);
        public static void Verify()
        {
            var owner=new GameObject("Label proof source");owner.SetActive(false);
            var points=owner.AddComponent<PointRenderer>();
            var cameraRoot=new GameObject("Label proof camera");var camera=cameraRoot.AddComponent<Camera>();camera.transform.position=new Vector3(0,0,-2);
            var root=new GameObject("Bounded label proof");var motion=root.AddComponent<MotionSystem>();var labels=root.AddComponent<LabelPresenter>();
            var theme=ScriptableObject.CreateInstance<RerunTheme>();
            try
            {
                labels.font=AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(LabelFontAssets.Ensure());
                labels.points=points;labels.view=camera;labels.motion=motion;labels.theme=theme;
                motion.theme=theme;motion.reducedMotion=true;motion.requested=true;
                for(var step=0;step<120;step++)motion.EvaluateAt(Time.realtimeSinceStartupAsDouble+step*.02);
                Require(motion.Opacity>.99f,"proof content did not reveal");
                var source=Enumerable.Range(0,400).Select(i=>new WorldLabel{anchor=new[]{i*.01f,0f,0f},text="label "+i,rgba=new byte[]{255,255,255,128},source_instance=(uint)i}).ToArray();
                var entity=new SceneEntity{entity_idx=23,view_id=4,kind="labels",labels=source};
                labels.SetScene(new[]{entity},1,200);Present(labels);
                Require(labels.VisibleCount==200&&labels.PoolCount==200&&labels.InstanceAt(0)==0,"nearest200 source labels not retained");
                Require(labels.KeyAt(0).Equals(entity.Key),"source/view identity changed");
                camera.transform.position=new Vector3(3.99f,0,-2);Present(labels);
                Require(labels.InstanceAt(0)==399&&labels.PoolCount==200,"camera movement did not recycle nearest labels");
                points.recordingCenter=new Vector3(1,0,0);owner.transform.position=new Vector3(3,4,5);owner.transform.localScale=Vector3.one*.5f;
                Present(labels);var index=labels.InstanceAt(0);var expected=owner.transform.TransformPoint(new Vector3(source[index].anchor[0]-1,0,0));
                Require(Vector3.Distance(labels.AnchorAt(0),expected)<.00001f,"recording center or workspace transform applied twice");
                var longLabel=new WorldLabel{anchor=new[]{0f,0f,0f},text="<b>"+new string('x',500)+"</b>",rgba=new byte[]{255,0,0,255},source_instance=9};
                labels.SetScene(new[]{new SceneEntity{entity_idx=23,kind="labels",labels=new[]{longLabel}}},2,1);Present(labels);
                Require(labels.VisibleCount==1&&labels.TruncatedTextCount==1&&labels.TextAt(0).Length==256&&!labels.GraphicAt(0).richText,"bounded plain source text did not reach TMP");
                labels.GraphicAt(0).ForceMeshUpdate(true,true);
                Require(labels.GraphicAt(0).textInfo.characterCount<=256,"unbounded glyph geometry");
                labels.SetScene(Array.Empty<SceneEntity>(),3,200);Present(labels);Require(labels.VisibleCount==0&&labels.PoolCount==200,"clear failed to recycle labels");
                labels.SetScene(new[]{entity},4,12);Present(labels);Require(labels.VisibleCount==12&&labels.PoolCount==200,"reverse seek duplicated label resources");
                labels.ResetScene();Require(labels.VisibleCount==0&&labels.CandidateCount==0,"recording reset retained labels");
                var path=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"m2","labels-gpu-verification.json");Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path,new JObject{["passed"]=true,["candidate_labels"]=400,["maximum_visible"]=200,["pool_after_clear_reverse"]=200,["nearest_camera_reselection"]=true,["transformed_anchors"]=true,["plain_text_glyph_limit"]=256,["font_shader"]=labels.font.material.shader.name}.ToString());
                Debug.Log("RERUN_XR_LABELS_PASS nearest=200 pool=200 transformed=true glyph_limit=256");
            }
            finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(owner);UnityEngine.Object.DestroyImmediate(cameraRoot);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
