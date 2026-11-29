#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Production caption typography, world layout and encoded review images; no microphone claim.</summary>
    public static class NarratorCaptionLayoutVerification
    {
        const int Layer=29;
        static void Need(bool condition,string reason){if(!condition)throw new InvalidOperationException("Narrator caption layout: "+reason);}
        public static void Run()
        {
            try{Verify();RerunXR.Presentation.Editor.UniformButtonHoverVerification.Verify();EditorApplication.Exit(0);}
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
        public static void Verify()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            string output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"ui-audit","sphere-caption-layout");Directory.CreateDirectory(output);
            var cameraRoot=new GameObject("Caption production verification camera",typeof(Camera),typeof(AudioListener));var camera=cameraRoot.GetComponent<Camera>();camera.enabled=false;camera.transform.position=new Vector3(0,1.35f,-1.25f);camera.fieldOfView=60;camera.aspect=4f/3;camera.nearClipPlane=.03f;camera.farClipPlane=10;camera.cullingMask=1<<Layer;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.035f,.045f,.055f);
            var root=new GameObject("Production sphere and caption layout");var theme=ScriptableObject.CreateInstance<RerunTheme>();var owner=root.AddComponent<WorkspacePresenter>();owner.enabled=false;owner.theme=theme;owner.view=camera;
            var narrator=root.AddComponent<NarratorCoordinator>();typeof(WorkspacePresenter).GetProperty("AssistantNarrator").SetValue(owner,narrator);narrator.Initialize(owner);
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
            var caption=(NarratorCaptionPresenter)typeof(NarratorCoordinator).GetField("captions",fields).GetValue(narrator);var orb=(NarratorOrbPresenter)typeof(NarratorCoordinator).GetField("orb",fields).GetValue(narrator);
            var target=new RenderTexture(1200,900,24,RenderTextureFormat.ARGB32);target.Create();camera.targetTexture=target;var pixels=new Texture2D(1200,900,TextureFormat.RGBA32,false);var cases=new JArray();var report=new JObject{["scope"]="Actual production narrator sphere, TMP captions and overlay rendering; fixed public text fixtures, no headset or microphone claim",["cases"]=cases};
            var stack=root.GetComponentsInChildren<RectTransform>(true).Single(item=>item.name=="Assistant captions");var transcript=root.GetComponentsInChildren<TMP_Text>(true).Single(item=>item.name=="Assistant caption text");var status=root.GetComponentsInChildren<TMP_Text>(true).Single(item=>item.name=="Assistant status");
            Vector3 centre=camera.transform.position+camera.transform.forward*1.25f;
            const string response="Go2 follows the recorded route through the office. The coloured points show live LiDAR returns, while the grey prior map provides context. You can pause playback, move the data, or choose Follow Object to keep the robot centred as it moves. ";
            void Place(Vector3 position){
                // Seed once before observing movement; the fixture must allow the
                // production speed bound to cover each requested world distance.
                orb.Advance(camera,null,0,0,true,false,false,true);
                float distance=Vector3.Distance(orb.Position,position);
                int frames=Mathf.CeilToInt((distance/NarratorPlacement.CalmMaximumSpeed+6f)*60);
                orb.BeginManualPlacement();orb.MoveManualPlacement(position);orb.EndManualPlacement();
                var previous=orb.Position;
                for(int frame=0;frame<frames;frame++){
                    orb.Advance(camera,position,1f/60,0,true,false,false,true);
                    Need(Vector3.Distance(previous,orb.Position)<=NarratorPlacement.CalmMaximumSpeed/60+.00002f,"caption fixture sphere jumped during smooth travel");previous=orb.Position;
                }
                Need(Vector3.Distance(orb.Position,position)<.0001f,"actual released sphere did not settle at fixture pose");
            }
            void Advance(bool playing=false){caption.Advance(camera,playing,orb.Position,orb.VisualRadius);Canvas.ForceUpdateCanvases();if(status.isActiveAndEnabled)status.ForceMeshUpdate();if(transcript.isActiveAndEnabled)transcript.ForceMeshUpdate();}
            void CheckGeometry(bool allowViewportClip=false)
            {
                Need(Vector3.Dot(stack.up,Vector3.up)>.99999f,"text lost world-up orientation");Need(Mathf.Abs(transcript.rectTransform.anchoredPosition.x)<.00001f&&Mathf.Abs(status.rectTransform.anchoredPosition.x)<.00001f,"text rows do not share the horizontal centre");Need(transcript.alignment==TextAlignmentOptions.Center&&status.alignment==TextAlignmentOptions.Center,"copy is not centred");Need(transcript.maxVisibleLines==2,"transcript is not bounded to two lines");
                Need(Vector3.Distance(stack.position,orb.Position-Vector3.up*(caption.ReserveSkipSlot?OnboardingController.SkipCaptionTopOffset:orb.VisualRadius+NarratorCaptionPresenter.SphereGap))<.00001f,"caption does not anchor below its reserved sphere/Skip slot");
                var corners=new Vector3[4];stack.GetWorldCorners(corners);if(!allowViewportClip)foreach(var corner in corners){var p=camera.WorldToViewportPoint(corner);Need(p.z>camera.nearClipPlane&&p.x>=.04f&&p.x<=.96f&&p.y>=.04f&&p.y<=.96f,"caption frame extends outside the readable viewport");}
                foreach(var text in new[]{status,transcript}){
                    if(!text.isActiveAndEnabled)continue;
                    var visible=text.textInfo.characterInfo.Take(text.textInfo.characterCount).Where(item=>item.isVisible).ToArray();Need(visible.Length>0,"visible text has no rendered glyphs");Need(visible.Select(item=>item.lineNumber).Distinct().Count()<=2,"visible text exceeded two lines");
                    foreach(var character in visible)foreach(var p in new[]{character.bottomLeft,character.topRight}){
                        Vector3 local=stack.InverseTransformPoint(text.rectTransform.TransformPoint(p));Need(local.x>=stack.rect.xMin+.5f&&local.x<=stack.rect.xMax-.5f&&local.y>=stack.rect.yMin+.5f&&local.y<=stack.rect.yMax-.5f,"rendered glyph escaped its background frame");
                    }
                }
            }
            void Capture(string name)
            {
                foreach(var item in root.GetComponentsInChildren<Transform>(true))item.gameObject.layer=Layer;
                Canvas.ForceUpdateCanvases();camera.Render();var before=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,target.width,target.height),0,0);pixels.Apply();RenderTexture.active=before;File.WriteAllBytes(Path.Combine(output,name+".png"),pixels.EncodeToPNG());
                cases.Add(new JObject{["name"]=name,["file"]=name+".png",["world_width_metres"]=caption.WorldSize.x,["world_height_metres"]=caption.WorldSize.y,["viewport_constrained"]=caption.ViewportConstrained,["status_visible"]=caption.StatusVisible,["transcript_visible"]=caption.TranscriptVisible,["transcript_max_lines"]=caption.TranscriptLineLimit});
            }
            try{
                Place(centre);caption.Show("Listening",120);Advance();CheckGeometry();Need(caption.WorldSize.x<.15f&&caption.WorldSize.y<.05f,"short status retained an oversized empty panel");Need(!caption.TranscriptVisible,"status-only state kept an empty transcript row");Capture("01-compact-listening");
                caption.Show("Thinking…",120);caption.ShowTranscript("What is Go2 doing?");Advance();CheckGeometry();Capture("02-recognized-user-thinking");
                caption.Show("Speaking",120);caption.ShowTranscript(response+response+response);Advance(true);CheckGeometry();Need(caption.WorldSize.x<=.361f&&caption.WorldSize.y<.12f,"long response grew an unbounded panel");Capture("03-two-line-agent-response");
                caption.Clear();caption.Show("Cannot reach the voice service. Check your internet connection.",120);Advance();CheckGeometry();Need(caption.WorldSize.y<.06f,"error status retains unused transcript space");Capture("04-wrapped-error");
                foreach(var fixture in new[]{new {Name="05-left-edge",Point=new Vector3(.055f,.58f,1.25f)},new {Name="06-right-edge",Point=new Vector3(.945f,.58f,1.25f)},new {Name="07-bottom-edge",Point=new Vector3(.5f,.11f,1.25f)}}){
                    caption.Show("Speaking",120);caption.ShowTranscript(response);Place(camera.ViewportToWorldPoint(fixture.Point));Advance(true);CheckGeometry(true);Need(Vector3.Distance(caption.PresentedAnchor,caption.RequestedAnchor)<.00001f,"viewport edge moved the caption world anchor");Capture(fixture.Name);
                }
                camera.transform.rotation=Quaternion.Euler(14,0,18);Place(camera.ViewportToWorldPoint(new Vector3(.5f,.6f,1.25f)));Advance(true);CheckGeometry();Capture("08-head-pitch-and-roll-upright");
                camera.transform.rotation=Quaternion.identity;Place(centre);caption.Clear();caption.Show("Listening",120);Advance();var size=caption.WorldSize;
                foreach(float parentScale in new[]{.25f,4f}){root.transform.localScale=Vector3.one*parentScale;Place(centre);Advance();CheckGeometry();Need(Vector2.Distance(size,caption.WorldSize)<.00001f,"workspace scale changed caption size");}Capture("09-independent-world-size");
                root.transform.localScale=Vector3.one;Place(centre);caption.ReserveSkipSlot=true;caption.Show("Speaking",120);caption.ShowTranscript(response+response);Advance(true);CheckGeometry();
                Need(stack.position.y<=orb.Position.y-OnboardingController.SkipWorldOffset-OnboardingController.SkipWorldSize.y*.5f-NarratorCaptionPresenter.SphereGap+.00001f,"caption overlaps the reserved Skip button");
                Need(caption.WorldSize.x<=caption.ReservedWorldSize.x+.00001f&&caption.WorldSize.y<=caption.ReservedWorldSize.y+.00001f,"caption escaped its fixed cluster reservation");Capture("11-reserved-skip-caption-slot");
                var fixedSize=caption.WorldSize;camera.transform.position-=Vector3.forward*.5f;Advance(true);Need(Vector2.Distance(fixedSize,caption.WorldSize)<.00001f,"viewer distance changed world caption size");camera.transform.position+=Vector3.forward*.5f;caption.ReserveSkipSlot=false;
                caption.Clear();Advance();Need(!caption.StatusVisible&&!caption.TranscriptVisible&&!stack.gameObject.activeSelf,"cleared caption leaves an empty background");Capture("10-cleared-no-box");
                report["result"]="passed";report["transcript_area_count"]=1;report["maximum_visible_transcript_lines"]=2;File.WriteAllText(Path.Combine(output,"verification.json"),report.ToString());Debug.Log("RERUN_XR_CAPTION_LAYOUT_PASS "+output);
            }catch(Exception error){report["result"]="failed";report["error"]=error.ToString();File.WriteAllText(Path.Combine(output,"verification.json"),report.ToString());throw;}
            finally{camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(theme);UnityEngine.Object.DestroyImmediate(cameraRoot);UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(pixels);}
        }
    }
}
#endif
