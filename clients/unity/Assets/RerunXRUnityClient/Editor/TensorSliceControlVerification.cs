#if UNITY_EDITOR
using System;using System.IO;using System.Linq;using Newtonsoft.Json.Linq;using RerunXR.Client;using TMPro;using UnityEditor;using UnityEngine;
namespace RerunXR.Presentation.Editor {
 public static class TensorSliceControlVerification {
  public static void Run(){try{Check();EditorApplication.Exit(0);}catch(Exception e){Debug.LogException(e);EditorApplication.Exit(1);}}
  public static void Check(){var fixture=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/tensors/scalar-image.json"))));var hex=(string)fixture["frame_hex"];var bytes=Enumerable.Range(0,hex.Length/2).Select(i=>Convert.ToByte(hex.Substring(i*2,2),16)).ToArray();using var resource=new TensorResidency.Resource(new ScalarImageTile(bytes));var root=new GameObject("Exact slice control",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));var theme=ScriptableObject.CreateInstance<RerunTheme>();root.GetComponent<CanvasGroup>().alpha=1;
   try{var panel=root.AddComponent<TensorPanelRenderer>();panel.Initialize(theme,Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF"),null);var raw=JObject.Parse(@"{'dimensions':[{'size':2},{'size':2},{'size':212}],'selection':{'width':{'dimension':0,'invert':false},'height':{'dimension':1,'invert':false},'indices':{'2':106},'sliders':[2],'source_width':2,'source_height':2},'width':2,'height':2,'value_range':[0,1],'gamma':1,'colormap':'Grayscale','filter':'Nearest','static_data':true}");panel.SetPresentation(new SceneEntity{kind="tensor",rate=new Rate(),Parameters=new JObject{["entity_path"]="/MRI",["source_dtype"]="f32"}},new TensorParameters(raw),resource);long selected=-1;panel.ControlsRequested+=(key,c)=>selected=c["selection"]["indices"]["2"].Value<long>();Ray At(float x)=>new Ray(root.transform.TransformPoint(new Vector3(x,-317,-.2f)),root.transform.forward);
    foreach(var pair in new[]{(-330f,0L),(340f,211L),(5f,106L),(-340f,0L),(349f,211L)}){panel.Pointer(At(pair.Item1),true,true);panel.Pointer(At(pair.Item1),false,false);if(selected!=pair.Item2)throw new InvalidOperationException("Slice thumb/hit mismatch: "+pair+" selected "+selected);}
    panel.Pointer(At(-330),true,true);panel.Pointer(At(5),false,true);panel.Pointer(At(340),false,false);if(selected!=211)throw new InvalidOperationException("Final slice release was not exact");Debug.Log("RERUN_XR_SLICE_INPUT_PASS visible endpoints, midpoint, padding clamps and final release map to exact source indices");
   }finally{UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(theme);}
  }
 }
}
#endif
