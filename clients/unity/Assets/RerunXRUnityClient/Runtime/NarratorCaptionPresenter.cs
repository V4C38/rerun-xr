using System;
using TMPro;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Owns caption typography, lifetime and spatial presentation; no assistant policy.</summary>
    public sealed class NarratorCaptionPresenter : IDisposable
    {
        readonly RectTransform root;
        readonly TMP_Text copy,status;
        public bool TranscriptVisible=>root!=null&&root.gameObject.activeInHierarchy&&copy.isActiveAndEnabled&&!string.IsNullOrWhiteSpace(copy.text);
        public bool StatusVisible=>root!=null&&root.gameObject.activeInHierarchy&&status.isActiveAndEnabled&&!string.IsNullOrWhiteSpace(status.text);
        public int TranscriptLineLimit=>copy.maxVisibleLines;
        float statusUntil;
        float until;
        public NarratorCaptionPresenter(Transform parent)
        {
            var node=new GameObject("Assistant captions",typeof(RectTransform),typeof(Canvas));node.transform.SetParent(parent,false);root=node.GetComponent<RectTransform>();root.sizeDelta=new Vector2(720,164);root.localScale=Vector3.one*.0006f;
            var canvas=node.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.overrideSorting=true;canvas.sortingOrder=2010;
            var background=RerunPanelChrome.Surface(root,"Caption background",new Rect(-360,-82,720,164),new Color(.015f,.015f,.02f,.95f),10);background.raycastTarget=false;
            var text=new GameObject("Assistant caption text",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));text.transform.SetParent(root,false);copy=text.GetComponent<TextMeshProUGUI>();copy.font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");copy.fontSize=27;copy.alignment=TextAlignmentOptions.MidlineLeft;copy.color=Color.white;copy.richText=false;copy.raycastTarget=false;copy.textWrappingMode=TextWrappingModes.Normal;copy.overflowMode=TextOverflowModes.Ellipsis;copy.rectTransform.sizeDelta=new Vector2(680,82);copy.rectTransform.anchoredPosition=new Vector2(0,-25);copy.maxVisibleLines=2;
            var statusNode=new GameObject("Assistant status",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));statusNode.transform.SetParent(root,false);status=statusNode.GetComponent<TextMeshProUGUI>();status.font=copy.font;status.fontSize=24;status.alignment=TextAlignmentOptions.MidlineLeft;status.color=new Color(.76f,.83f,.88f);status.richText=false;status.raycastTarget=false;status.textWrappingMode=TextWrappingModes.NoWrap;status.overflowMode=TextOverflowModes.Ellipsis;status.rectTransform.sizeDelta=new Vector2(680,38);status.rectTransform.anchoredPosition=new Vector2(0,48);node.SetActive(false);
        }
        public void Show(string text,float seconds)
        {
            if(string.IsNullOrWhiteSpace(text))return;
            status.text=text.Length>120?text.Substring(0,117)+"…":text;statusUntil=Time.unscaledTime+Mathf.Clamp(seconds,1,120);root.gameObject.SetActive(true);
        }
        public void ShowTranscript(string text,float seconds=120){copy.text=string.IsNullOrWhiteSpace(text)?"":text.Length>360?text.Substring(0,357)+"…":text;until=Time.unscaledTime+seconds;root.gameObject.SetActive(!string.IsNullOrEmpty(copy.text)||Time.unscaledTime<=statusUntil);}
        public void Clear(){until=statusUntil=0;copy.text=status.text="";if(root!=null)root.gameObject.SetActive(false);}
        public void Advance(Camera camera,bool speechPlaying,Vector3? spherePosition=null)
        {
            if(root==null||!root.gameObject.activeSelf)return;
            if(Time.unscaledTime>statusUntil)status.text="";
            if(Time.unscaledTime>until&&!speechPlaying)copy.text="";
            if(string.IsNullOrEmpty(status.text)&&string.IsNullOrEmpty(copy.text)){root.gameObject.SetActive(false);return;}
            var head=camera.transform;var position=(spherePosition??head.position+head.forward*1.25f)-Vector3.up*.16f;
            var forward=Vector3.ProjectOnPlane(position-head.position,Vector3.up);if(forward.sqrMagnitude<.00001f)forward=Vector3.ProjectOnPlane(head.forward,Vector3.up);if(forward.sqrMagnitude<.00001f)forward=Vector3.forward;
            root.SetPositionAndRotation(position,Quaternion.LookRotation(forward,Vector3.up));
        }
        public void Dispose(){if(root==null)return;if(Application.isPlaying)UnityEngine.Object.Destroy(root.gameObject);else UnityEngine.Object.DestroyImmediate(root.gameObject);}
    }
}
