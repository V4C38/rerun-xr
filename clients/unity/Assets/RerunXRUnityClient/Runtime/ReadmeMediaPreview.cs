using System;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    // A maximum of two already-resident/local images. Never fetch URLs from a recorded document.
    public sealed class ReadmeMediaPreview:MonoBehaviour
    {
        string[] references=Array.Empty<string>();readonly RawImage[] images=new RawImage[2];WorkspacePresenter owner;
        public void SetDocument(string text)
        {
            references=Regex.Matches(text??"",@"!\[[^\]\r\n]*\]\(([^)\r\n]{1,512})\)").Cast<Match>().Take(2).Select(match=>match.Groups[1].Value).ToArray();
            for(int i=0;i<2;i++)if(images[i]!=null)images[i].gameObject.SetActive(false);
        }
        public static string Excerpt(string text)
        {
            var lines=(text??"").Replace("\r","").Split('\n');var title=lines.FirstOrDefault(line=>line.TrimStart().StartsWith("#"))??lines.FirstOrDefault(line=>!string.IsNullOrWhiteSpace(line))??UiLocalization.Text("Recording");
            var description=string.Join(" ",lines.SkipWhile(line=>line!=title).Skip(1).SkipWhile(string.IsNullOrWhiteSpace).TakeWhile(line=>!string.IsNullOrWhiteSpace(line)).Where(line=>!line.TrimStart().StartsWith("![")));
            description=string.Join(" ",Regex.Split(description,@"(?<=[.!?])\s+").Take(2));if(description.Length>160)description=description.Substring(0,160).TrimEnd()+"…";
            if(title.Length>38)title=title.Substring(0,35)+"…";if(!title.TrimStart().StartsWith("#"))title="# "+title;return title+"\n"+description;
        }
        void LateUpdate()
        {
            if(references.Length==0)return;if(owner==null)owner=FindFirstObjectByType<WorkspacePresenter>();
            for(int i=0;i<references.Length;i++){
                Texture texture=null;var reference=references[i];
                if(reference.StartsWith("resource:",StringComparison.Ordinal))texture=Resources.Load<Texture2D>(reference.Substring(9));
                else if(owner?.Session!=null&&!reference.Contains("://")){var entity=owner.Session.Scene.Representations.FirstOrDefault(item=>item.kind=="image"&&(string)item.Parameters["entity_path"]==reference);if(entity!=null&&owner.images.TryPresented(entity.Key,out _,out var resource,out _))texture=resource.Texture;}
                if(images[i]==null){var node=new GameObject("README media "+i,typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));node.transform.SetParent(transform,false);images[i]=node.GetComponent<RawImage>();images[i].raycastTarget=false;images[i].material=WristOverlay.SurfaceRaster;}
                var image=images[i];image.gameObject.SetActive(texture!=null);if(texture==null)continue;image.texture=texture;
                float width=references.Length==1?672:328,height=104,aspect=texture.width/(float)Mathf.Max(1,texture.height);var size=width/height>aspect?new Vector2(height*aspect,height):new Vector2(width,width/aspect);image.rectTransform.sizeDelta=size;image.rectTransform.anchoredPosition=new Vector2(references.Length==1?0:i==0?-172:172,-132);
            }
        }
    }
}
