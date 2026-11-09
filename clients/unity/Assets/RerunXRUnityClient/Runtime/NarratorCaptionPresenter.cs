using System;
using TMPro;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Owns caption typography, lifetime and spatial presentation; no assistant policy.</summary>
    public sealed class NarratorCaptionPresenter : IDisposable
    {
        readonly RectTransform root;
        readonly TMP_Text copy;
        float until;
        public NarratorCaptionPresenter(Transform parent)
        {
            var node=new GameObject("Assistant captions",typeof(RectTransform),typeof(Canvas));node.transform.SetParent(parent,false);root=node.GetComponent<RectTransform>();root.sizeDelta=new Vector2(720,116);root.localScale=Vector3.one*.0006f;
            var canvas=node.GetComponent<Canvas>();canvas.renderMode=RenderMode.WorldSpace;canvas.overrideSorting=true;canvas.sortingOrder=2010;
            var background=RerunPanelChrome.Surface(root,"Caption background",new Rect(-360,-58,720,116),new Color(.015f,.015f,.02f,.95f),10);background.raycastTarget=false;
            var text=new GameObject("Assistant caption text",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));text.transform.SetParent(root,false);copy=text.GetComponent<TextMeshProUGUI>();copy.font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");copy.fontSize=27;copy.alignment=TextAlignmentOptions.MidlineLeft;copy.color=Color.white;copy.richText=false;copy.raycastTarget=false;copy.textWrappingMode=TextWrappingModes.Normal;copy.overflowMode=TextOverflowModes.Ellipsis;copy.rectTransform.sizeDelta=new Vector2(680,100);node.SetActive(false);
        }
        public void Show(string text,float seconds)
        {
            if(string.IsNullOrWhiteSpace(text))return;
            copy.text=text.Length>360?text.Substring(0,357)+"…":text;until=Time.unscaledTime+Mathf.Clamp(seconds,1,60);root.gameObject.SetActive(true);
        }
        public void Clear(){until=Time.unscaledTime;if(root!=null)root.gameObject.SetActive(false);}
        public void Advance(Camera camera,bool speechPlaying)
        {
            if(root==null||!root.gameObject.activeSelf)return;
            if(Time.unscaledTime>until&&!speechPlaying){root.gameObject.SetActive(false);return;}
            var head=camera.transform;root.SetPositionAndRotation(head.position+head.forward*1.25f-head.up*.38f,Quaternion.LookRotation(head.forward,head.up));
        }
        public void Dispose(){if(root==null)return;if(Application.isPlaying)UnityEngine.Object.Destroy(root.gameObject);else UnityEngine.Object.DestroyImmediate(root.gameObject);}
    }
}
