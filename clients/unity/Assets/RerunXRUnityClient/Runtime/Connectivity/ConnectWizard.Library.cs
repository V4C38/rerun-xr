using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client.Packages;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation.Connectivity
{
    public sealed partial class ConnectWizard
    {
        Func<IReadOnlyList<InstalledRecording>> installedRecordings;
        Func<InstalledRecording,CancellationToken,Task> openInstalledRecording;
        Func<string,CancellationToken,Task> deleteInstalledRecording;
        Func<IReadOnlyList<BundledRecordingInfo>> bundledExamples;
        Func<BundledRecordingInfo,CancellationToken,Task> openBundledExample;
#if DEVELOPMENT_BUILD || UNITY_EDITOR
        Func<CancellationToken,Task> openDevelopmentRecording;
        public void ConfigureDevelopmentRecording(Func<CancellationToken,Task> open) { openDevelopmentRecording=open; }
#endif
        const string ShowExamplesKey="rerunxr.show-example-content";
        public bool ShowExampleContent=>PlayerPrefs.GetInt(ShowExamplesKey,1)!=0;
        public Action CancelLocalOpening;
        bool openingLocal;public bool OpeningRecording=>openingLocal;
        public long OpeningCancellationRevision {get;private set;}
        int localLibraryPage;
        string deletingIdentity;
        public void ConfigureLocalLibrary(Func<IReadOnlyList<InstalledRecording>> list,Func<InstalledRecording,CancellationToken,Task> open,Func<string,CancellationToken,Task> delete)
        {installedRecordings=list;openInstalledRecording=open;deleteInstalledRecording=delete;}
        public void ConfigureBundledExamples(Func<IReadOnlyList<BundledRecordingInfo>> list,Func<BundledRecordingInfo,CancellationToken,Task> open)
        {bundledExamples=list;openBundledExample=open;}
        public void ShowLocalLibrary(){Reopen();Show("local-library");}
        sealed class LibraryCard
        {
            internal string Name,Title,Status,Identity;internal bool ModelPreview;internal Texture Thumbnail;internal Func<Texture> LoadThumbnail;internal Action Open,Delete;
        }
        static string Duration(double seconds)=>seconds<=0?UiLocalization.Text("Static"):seconds<60?UiLocalization.Format("{0} seconds",Math.Round(seconds)):TimeSpan.FromSeconds(seconds).ToString(@"m\:ss");
        void CropPreview(RawImage image,Vector2 size){
            if(image.texture==null){image.color=new Color(.08f,.08f,.08f,1);return;}
            MenuSpatialImage.Attach(image,()=>reducedMotion?.Invoke()??false);
            float source=image.texture.width/(float)image.texture.height,target=size.x/size.y;
            if(source>target){float fraction=target/source;image.uvRect=new Rect((1-fraction)*.5f,0,fraction,1);}else{float fraction=source/target;image.uvRect=new Rect(0,(1-fraction)*.5f,1,fraction);}
        }
        void FitModelPreview(RawImage image,Vector2 available){
            if(image.texture==null){CropPreview(image,available);return;}
            MenuSpatialImage.Attach(image,()=>reducedMotion?.Invoke()??false);
            float ratio=image.texture.width/(float)image.texture.height;
            image.rectTransform.sizeDelta=ratio>available.x/available.y?new Vector2(available.x,available.x/ratio):new Vector2(available.y*ratio,available.y);
            image.uvRect=new Rect(0,0,1,1);
        }
        public void ResetCarousel(){carouselIndex=0;}
        int carouselIndex;float carouselOffset;RectTransform carouselTrack;
        readonly List<(Control Control,Rect Original)> carouselControls=new List<(Control,Rect)>();
        Texture ExampleThumbnail(BundledRecordingInfo example){var resource=example.ThumbnailResource??"";if(resource.EndsWith(".png")||resource.EndsWith(".jpg"))resource=resource.Substring(0,resource.Length-4);return Resources.Load<Texture2D>(resource);}
        RawImage Preview(string name,Texture texture,Rect area,bool containModel=false){var go=new GameObject(name,typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));go.transform.SetParent(content,false);var image=go.GetComponent<RawImage>();image.texture=texture;image.raycastTarget=false;image.rectTransform.anchoredPosition=area.center;image.rectTransform.sizeDelta=area.size;if(containModel)FitModelPreview(image,area.size);else CropPreview(image,area.size);pageObjects.Add(go);return image;}
        void DrawHomeGallery()
        {
            carouselControls.Clear();SetMessage("");
            Preview("Rerun hero",Resources.Load<Texture2D>("RerunXR/Brand/MenuHero"),new Rect(-452,114,904,240));
            var veil=Preview("Hero readability",Texture2D.whiteTexture,new Rect(-452,114,904,240));veil.material=new Material(Resources.Load<Shader>("MenuHeroVeil"));veil.gameObject.AddComponent<OwnedUiMaterial>().Value=veil.material;
            var logo=Preview("Rerun wordmark",Resources.Load<Texture2D>("RerunXR/Brand/RerunWordmark"),new Rect(-420,245,260,63));logo.uvRect=new Rect(0,0,1,1);var xr=Preview("XR wordmark",Resources.Load<Texture2D>("RerunXR/Brand/XRWordmark"),new Rect(-154,245,118,63));xr.uvRect=new Rect(0,0,1,1);
            var tagline=Label(UiLocalization.Text("The Data Layer for Physical AI"),new Rect(-420,168,700,60));tagline.fontSize=28;tagline.color=theme.textStrong;
            Button("preferences",UiLocalization.Text("Settings"),new Rect(216,274,212,60),()=>Show("settings"));
            var heading=Label(UiLocalization.Text("Explore a replay"),new Rect(-452,64,600,44));heading.fontSize=26;heading.color=theme.textStrong;
            var mask=new GameObject("Replay carousel",typeof(RectTransform),typeof(RectMask2D));mask.transform.SetParent(content,false);var maskRect=mask.GetComponent<RectTransform>();maskRect.anchoredPosition=new Vector2(0,-58);maskRect.sizeDelta=new Vector2(904,240);pageObjects.Add(mask);
            var track=new GameObject("Carousel track",typeof(RectTransform));track.transform.SetParent(mask.transform,false);carouselTrack=track.GetComponent<RectTransform>();carouselTrack.anchoredPosition=new Vector2(0,58);carouselTrack.sizeDelta=new Vector2(904,240);
            var examples=(bundledExamples?.Invoke()??Array.Empty<BundledRecordingInfo>()).OrderBy(e=>e.DisplayOrder).ToArray();carouselIndex=Mathf.Clamp(carouselIndex,0,Mathf.Max(0,examples.Length-2));carouselOffset=-464*carouselIndex;
            for(int i=0;i<examples.Length;i++){
                var example=examples[i];float x=-452+i*464,y=-178;int start=pageObjects.Count;
                CreateButton("example-open-"+example.Id,"",new Rect(x,y,440,240),()=>OpenRecording(c=>openBundledExample(example,c),UiLocalization.Text(example.Title),ExampleThumbnail(example)));
                carouselControls.Add((controls[controls.Count-1],new Rect(x,y,440,240)));
                Preview(example.Title+" preview",ExampleThumbnail(example),new Rect(x+12,y+92,416,136),true);
                var title=Label(UiLocalization.Text(example.Title),new Rect(x+16,y+36,408,52));title.fontSize=22;title.color=theme.textStrong;
                var detail=Label(Duration(example.DurationSeconds)+UiLocalization.Text(" · Offline"),new Rect(x+16,y,408,36));detail.fontSize=16;detail.color=theme.text;
                foreach(var item in pageObjects.Skip(start).ToArray())if(item.transform.parent==content)item.transform.SetParent(carouselTrack,false);
            }
            Button("carousel-left","‹",new Rect(-452,-258,112,60),()=>{if(carouselIndex>0){carouselIndex--;carouselStarted=PresentationTime.Now;carouselFrom=carouselOffset;}});
            Button("local-library",UiLocalization.Text("All replays"),new Rect(-324,-258,648,60),()=>Show("local-library"));
            Button("carousel-right","›",new Rect(340,-258,112,60),()=>{if(carouselIndex<examples.Length-2){carouselIndex++;carouselStarted=PresentationTime.Now;carouselFrom=carouselOffset;}});
            Button("connect-rerun",UiLocalization.Text("Connect to Rerun XR Desktop"),new Rect(-452,-350,904,64),()=>Show("connect"));
            UpdateCarousel(true);
        }
        float carouselStarted=-1,carouselFrom;
        void UpdateCarousel(bool snap=false){if(page!="home"||tourWelcome||carouselTrack==null)return;float t=snap?1:Mathf.Clamp01((PresentationTime.Now-carouselStarted)/.25f);carouselOffset=Mathf.Lerp(carouselFrom,-464*carouselIndex,Mathf.SmoothStep(0,1,t));carouselTrack.anchoredPosition=new Vector2(carouselOffset,58);foreach(var entry in carouselControls){var rect=entry.Original;rect.x+=carouselOffset;entry.Control.Rect=rect;entry.Control.Enabled=rect.xMin>=-453&&rect.xMax<=453&&t>=.999f;}var all=bundledExamples?.Invoke()?.Count??0;foreach(var control in controls){if(control.Name=="carousel-left")control.Enabled=carouselIndex>0;if(control.Name=="carousel-right")control.Enabled=carouselIndex<all-2;if(control.Name.StartsWith("carousel-")&&!control.Enabled)control.Background.color=theme.panel;}}
        void DrawLocalLibrary()
        {
            SetMessage(busy?UiLocalization.Text("Opening recording…"):UiLocalization.Text("Recordings available offline."));
            if(busy||openingLocal){DrawOpening();return;}
            Button("show-examples",UiLocalization.Text("Show example content: ")+(ShowExampleContent?UiLocalization.Text("On"):UiLocalization.Text("Off")),new Rect(-330,144,436,64),()=>{PlayerPrefs.SetInt(ShowExamplesKey,ShowExampleContent?0:1);PlayerPrefs.Save();localLibraryPage=0;Show("local-library");});
            Button("data-credits",UiLocalization.Text("Data credits"),new Rect(118,144,212,64),ShowDataCredits);
            try
            {
                var cards=new List<LibraryCard>();
                var examples=bundledExamples?.Invoke()??Array.Empty<BundledRecordingInfo>();
                if(ShowExampleContent||TutorialExamples)foreach(var example in examples.OrderBy(example=>TutorialExamples&&example.Id=="go2-moving"?-1:example.DisplayOrder))
                {
                    var selected=example;var resource=example.ThumbnailResource??"";if(resource.EndsWith(".jpg",StringComparison.OrdinalIgnoreCase)||resource.EndsWith(".png",StringComparison.OrdinalIgnoreCase))resource=resource.Substring(0,resource.Length-4);
                    cards.Add(new LibraryCard{ModelPreview=true,Name="example-open-"+example.Id,Title=UiLocalization.Text(example.Title),Status=Duration(example.DurationSeconds)+UiLocalization.Text(" · Bundled offline")+(example.Preview?"\nDevelopment preview":""),Thumbnail=Resources.Load<Texture2D>(resource),Open=()=>OpenRecording(cancellation=>openBundledExample(selected,cancellation),UiLocalization.Text(selected.Title),ExampleThumbnail(selected))});
                }
                var recordings=installedRecordings?.Invoke()??Array.Empty<InstalledRecording>();
                for(int i=0;i<recordings.Count;i++)
                {
                    var recording=recordings[i];string identity=recording.Manifest.Identity;
                    cards.Add(new LibraryCard{Name="local-open-"+i,Title=recording.Manifest.ApplicationId,Status=recording.Compatible?UiLocalization.Text("Installed · Available offline"):Short(recording.CompatibilityIssue,66),Identity=identity,LoadThumbnail=()=>RecordingThumbnailCache.Load(identity),Open=recording.Compatible?(Action)(()=>OpenInstalled(recording)):null,Delete=()=>{if(deletingIdentity!=identity){deletingIdentity=identity;Show("local-library");}else DeleteInstalled(identity);}});
                }
#if DEVELOPMENT_BUILD || UNITY_EDITOR
                // A legacy private preload remains available only when the curated set is absent.
                if(examples.Count==0&&ShowExampleContent&&openDevelopmentRecording!=null)cards.Add(new LibraryCard{Name="development-recording",Title=UiLocalization.Text("Preloaded recording"),Status=UiLocalization.Text("Development playback preview"),Open=()=>OpenRecording(openDevelopmentRecording)});
#endif
                int pages=Math.Max(1,(cards.Count+1)/2);localLibraryPage=Math.Min(localLibraryPage,pages-1);
                for(int row=0;row<2&&localLibraryPage*2+row<cards.Count;row++)DrawLibraryCard(cards[localLibraryPage*2+row],row);
                if(cards.Count==0)Label(UiLocalization.Text("No recordings installed."),new Rect(-330,32,660,100));
                if(pages>1)
                {
                    Button("local-previous",UiLocalization.Text("Previous"),new Rect(-330,-300,220,64),()=>{localLibraryPage=(localLibraryPage+pages-1)%pages;deletingIdentity=null;Show("local-library");});
                    var label=Label((localLibraryPage+1)+" / "+pages,new Rect(-94,-300,188,64));label.alignment=TextAnchor.MiddleCenter;
                    Button("local-next",UiLocalization.Text("Next"),new Rect(110,-300,220,64),()=>{localLibraryPage=(localLibraryPage+1)%pages;deletingIdentity=null;Show("local-library");});
                }
            }
            catch(Exception error){SetMessage(UiLocalization.Text("Recording library: ")+error.Message);}
        }
        void DrawLibraryCard(LibraryCard card,int row)
        {
            float y=-16-row*168;
            var rect=new Rect(-330,y,card.Delete==null?660:572,152);
            if(card.Open!=null)Button(card.Name,"",rect,card.Open);else{var background=RerunPanelChrome.Surface(content,card.Name,rect,theme.dataWell,6);pageObjects.Add(background.gameObject);}
            var imageObject=new GameObject("Recording thumbnail",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));imageObject.transform.SetParent(content,false);
            var image=imageObject.GetComponent<RawImage>();image.texture=card.Thumbnail??card.LoadThumbnail?.Invoke()??Resources.Load<Texture2D>("RerunXR/Brand/AppIcon");image.raycastTarget=false;
            var transform=imageObject.GetComponent<RectTransform>();transform.anchoredPosition=new Vector2(-234,y+76);transform.sizeDelta=new Vector2(168,112);
            if(card.ModelPreview)FitModelPreview(image,new Vector2(168,112));else CropPreview(image,new Vector2(168,112));
            pageObjects.Add(imageObject);
            Label(Short(card.Title??UiLocalization.Text("Recording"),44),new Rect(-138,y+90,card.Delete==null?450:362,46));
            Label(card.Status??"",new Rect(-138,y+22,card.Delete==null?450:362,64));
            if(card.Delete!=null)Button("local-delete-"+card.Identity,deletingIdentity==card.Identity?UiLocalization.Text("Confirm"):UiLocalization.Text("Delete"),new Rect(254,y+44,76,64),card.Delete);
        }
        void OpenInstalled(InstalledRecording recording){if(openInstalledRecording!=null)OpenRecording(cancellation=>openInstalledRecording(recording,cancellation),recording.Manifest.ApplicationId,RecordingThumbnailCache.Load(recording.Manifest.Identity));}
        async void OpenRecording(Func<CancellationToken,Task> open,string title=null,Texture thumbnail=null)
        {
            if(busy||open==null)return;openingLocal=true;openingTitle=title??UiLocalization.Text("Recording");openingThumbnail=thumbnail;openingFraction=0;openingStage=UiLocalization.Text("Preparing recording");int version=BeginOperation(TimeSpan.FromMinutes(10));Show("local-library");
            try{await open(operation.Token);if(version==generation){busy=false;SetMessage(UiLocalization.Text("Preparing recording…"));}}
            catch(OperationCanceledException){if(version==generation){OpeningCancellationRevision++;openingLocal=false;busy=false;Show("local-library");SetMessage(UiLocalization.Text("Operation canceled. You can try again."));}}
            catch(Exception error){if(version==generation){openingLocal=false;busy=false;LastFailure=error;Show("local-library");SetMessage(error.Message);}}
        }
        public void DismissPresented(){ReportOpeningProgress(1,UiLocalization.Text("Ready"));openingLocal=false;CloseMenu();}
        public void CancelPendingOpening()=>CancelOpening();
        void CancelOpening(){if(!openingLocal)return;OpeningCancellationRevision++;openingLocal=false;AbortOperation();CancelLocalOpening?.Invoke();}
        async void DeleteInstalled(string identity)
        {
            if(busy||deleteInstalledRecording==null)return;int version=BeginOperation();Show("local-library");
            try{await deleteInstalledRecording(identity,operation.Token);if(version==generation){busy=false;deletingIdentity=null;Show("local-library");}}
            catch(OperationCanceledException){if(version==generation){openingLocal=false;busy=false;Show("local-library");SetMessage(UiLocalization.Text("Operation canceled. You can try again."));}}
            catch(Exception error){if(version==generation){openingLocal=false;busy=false;LastFailure=error;Show("local-library");SetMessage(error.Message);}}
        }
    }
}
