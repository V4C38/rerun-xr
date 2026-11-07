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
        bool openingLocal;
        int localLibraryPage;
        string deletingIdentity;
        public void ConfigureLocalLibrary(Func<IReadOnlyList<InstalledRecording>> list,Func<InstalledRecording,CancellationToken,Task> open,Func<string,CancellationToken,Task> delete)
        {installedRecordings=list;openInstalledRecording=open;deleteInstalledRecording=delete;}
        public void ConfigureBundledExamples(Func<IReadOnlyList<BundledRecordingInfo>> list,Func<BundledRecordingInfo,CancellationToken,Task> open)
        {bundledExamples=list;openBundledExample=open;}
        public void ShowLocalLibrary(){Reopen();Show("local-library");}
        sealed class LibraryCard
        {
            internal string Name,Title,Status,Identity;internal Texture Thumbnail;internal Func<Texture> LoadThumbnail;internal Action Open,Delete;
        }
        static string Duration(double seconds)=>seconds<=0?"Static":seconds<60?Math.Round(seconds)+" seconds":TimeSpan.FromSeconds(seconds).ToString(@"m\:ss");
        static void CropPreview(RawImage image,Vector2 size){
            if(image.texture==null){image.color=new Color(.08f,.08f,.08f,1);return;}
            float source=image.texture.width/(float)image.texture.height,target=size.x/size.y;
            if(source>target){float fraction=target/source;image.uvRect=new Rect((1-fraction)*.5f,0,fraction,1);}else{float fraction=source/target;image.uvRect=new Rect(0,(1-fraction)*.5f,1,fraction);}
        }
        void DrawHomeGallery()
        {
            SetMessage("The Data Layer for Physical AI");message.fontSize=24;message.color=theme.textStrong;
            message.rectTransform.anchoredPosition=new Vector2(-220,284);message.rectTransform.sizeDelta=new Vector2(440,84);message.alignment=TextAnchor.MiddleLeft;
            var wordmark=new GameObject("Rerun wordmark",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));wordmark.transform.SetParent(content,false);var logo=wordmark.GetComponent<RawImage>();logo.texture=Resources.Load<Texture2D>("RerunXR/Brand/RerunWordmark");logo.raycastTarget=false;logo.rectTransform.anchoredPosition=new Vector2(-328,362);logo.rectTransform.sizeDelta=new Vector2(240,58);pageObjects.Add(wordmark);
            var hero=Resources.Load<Texture2D>("RerunXR/Brand/MenuHero");
            var banner=new GameObject("Rerun hero",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));banner.transform.SetParent(content,false);
            banner.GetComponent<RawImage>().texture=hero;banner.GetComponent<RawImage>().raycastTarget=false;banner.GetComponent<RectTransform>().anchoredPosition=new Vector2(232,300);banner.GetComponent<RectTransform>().sizeDelta=new Vector2(440,180);CropPreview(banner.GetComponent<RawImage>(),new Vector2(440,180));pageObjects.Add(banner);
            var heading=Label("Explore a replay",new Rect(-452,160,600,44));heading.fontSize=28;heading.color=theme.textStrong;
            var examples=(bundledExamples?.Invoke()??Array.Empty<BundledRecordingInfo>()).OrderBy(e=>e.Id=="go2-moving"?0:e.Id=="arkit-scenes"?1:e.Id=="dicom-mri"?2:3).Take(4).ToArray();
            for(int i=0;i<examples.Length;i++){
                var example=examples[i];float x=-452+(i%2)*464,y=-56-(i/2)*240;var area=new Rect(x,y,440,220);
                CreateButton("example-open-"+example.Id,"",area,()=>OpenRecording(c=>openBundledExample(example,c)));
                var resource=example.ThumbnailResource??"";if(resource.EndsWith(".png")||resource.EndsWith(".jpg"))resource=resource.Substring(0,resource.Length-4);
                var imageObject=new GameObject(example.Title+" preview",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));imageObject.transform.SetParent(content,false);var image=imageObject.GetComponent<RawImage>();image.texture=Resources.Load<Texture2D>(resource);image.raycastTarget=false;
                image.rectTransform.anchoredPosition=new Vector2(x+220,y+144);image.rectTransform.sizeDelta=new Vector2(416,128);CropPreview(image,new Vector2(416,128));pageObjects.Add(imageObject);
                var title=Label(example.Id=="go2-moving"?"Unitree Go2":example.Title,new Rect(x+16,y+34,408,40));title.fontSize=22;title.color=theme.textStrong;
                var detail=Label(Duration(example.DurationSeconds)+" · Offline",new Rect(x+16,y+8,408,28));detail.fontSize=16;detail.color=theme.text;
            }
            Button("local-library","All replays",new Rect(-452,-392,340,64),()=>Show("local-library"));
            Button("connect-rerun","Connect to Rerun Desktop",new Rect(-96,-392,548,64),()=>Show("connect"));
            Button("preferences","Settings",new Rect(332,392,120,64),()=>Show("settings"));
        }
        void DrawLocalLibrary()
        {
            SetMessage(busy?"Opening recording…":"Recordings available offline.");
            if(busy){message.alignment=TextAnchor.MiddleCenter;message.rectTransform.anchoredPosition=Vector2.zero;message.rectTransform.sizeDelta=new Vector2(600,80);
                var track=RerunPanelChrome.Surface(content,"Opening progress",new Rect(-220,-64,440,10),theme.stroke,5);pageObjects.Add(track.gameObject);
                var progress=RerunPanelChrome.Surface(content,"Preparing recording",new Rect(-220,-64,140,10),theme.selection,5);pageObjects.Add(progress.gameObject);
                progress.gameObject.AddComponent<OpeningProgress>();
                Button("local-cancel","Cancel opening",new Rect(-330,-300,660,64),()=>{CancelOpening();Show("home");});return;}
            Button("show-examples","Show example content: "+(ShowExampleContent?"On":"Off"),new Rect(-330,144,660,64),()=>{PlayerPrefs.SetInt(ShowExamplesKey,ShowExampleContent?0:1);PlayerPrefs.Save();localLibraryPage=0;Show("local-library");});
            try
            {
                var cards=new List<LibraryCard>();
                var examples=bundledExamples?.Invoke()??Array.Empty<BundledRecordingInfo>();
                if(ShowExampleContent||TutorialExamples)foreach(var example in examples.OrderBy(example=>TutorialExamples&&example.Id=="go2-moving"?-1:example.Id.IndexOf("arkit",StringComparison.OrdinalIgnoreCase)>=0?0:example.Id.IndexOf("go2",StringComparison.OrdinalIgnoreCase)>=0?1:example.Id.IndexOf("mri",StringComparison.OrdinalIgnoreCase)>=0?2:3))
                {
                    var selected=example;var resource=example.ThumbnailResource??"";if(resource.EndsWith(".jpg",StringComparison.OrdinalIgnoreCase)||resource.EndsWith(".png",StringComparison.OrdinalIgnoreCase))resource=resource.Substring(0,resource.Length-4);
                    cards.Add(new LibraryCard{Name="example-open-"+example.Id,Title=example.Title,Status=Duration(example.DurationSeconds)+" · Bundled offline"+(example.Preview?"\nDevelopment preview":""),Thumbnail=Resources.Load<Texture2D>(resource),Open=()=>OpenRecording(cancellation=>openBundledExample(selected,cancellation))});
                }
                var recordings=installedRecordings?.Invoke()??Array.Empty<InstalledRecording>();
                for(int i=0;i<recordings.Count;i++)
                {
                    var recording=recordings[i];string identity=recording.Manifest.Identity;
                    cards.Add(new LibraryCard{Name="local-open-"+i,Title=recording.Manifest.ApplicationId,Status=recording.Compatible?"Installed · Available offline":Short(recording.CompatibilityIssue,66),Identity=identity,LoadThumbnail=()=>RecordingThumbnailCache.Load(identity),Open=recording.Compatible?(Action)(()=>OpenInstalled(recording)):null,Delete=()=>{if(deletingIdentity!=identity){deletingIdentity=identity;Show("local-library");}else DeleteInstalled(identity);}});
                }
#if DEVELOPMENT_BUILD || UNITY_EDITOR
                // A legacy private preload remains available only when the curated set is absent.
                if(examples.Count==0&&ShowExampleContent&&openDevelopmentRecording!=null)cards.Add(new LibraryCard{Name="development-recording",Title="Preloaded recording",Status="Development playback preview",Open=()=>OpenRecording(openDevelopmentRecording)});
#endif
                int pages=Math.Max(1,(cards.Count+1)/2);localLibraryPage=Math.Min(localLibraryPage,pages-1);
                for(int row=0;row<2&&localLibraryPage*2+row<cards.Count;row++)DrawLibraryCard(cards[localLibraryPage*2+row],row);
                if(cards.Count==0)Label("No recordings installed.",new Rect(-330,32,660,100));
                if(pages>1)
                {
                    Button("local-previous","Previous",new Rect(-330,-300,220,64),()=>{localLibraryPage=(localLibraryPage+pages-1)%pages;deletingIdentity=null;Show("local-library");});
                    var label=Label((localLibraryPage+1)+" / "+pages,new Rect(-94,-300,188,64));label.alignment=TextAnchor.MiddleCenter;
                    Button("local-next","Next",new Rect(110,-300,220,64),()=>{localLibraryPage=(localLibraryPage+1)%pages;deletingIdentity=null;Show("local-library");});
                }
            }
            catch(Exception error){SetMessage("Recording library: "+error.Message);}
        }
        void DrawLibraryCard(LibraryCard card,int row)
        {
            float y=-16-row*168;
            var rect=new Rect(-330,y,card.Delete==null?660:572,152);
            if(card.Open!=null)Button(card.Name,"",rect,card.Open);else{var background=RerunPanelChrome.Surface(content,card.Name,rect,theme.dataWell,6);pageObjects.Add(background.gameObject);}
            var imageObject=new GameObject("Recording thumbnail",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));imageObject.transform.SetParent(content,false);
            var image=imageObject.GetComponent<RawImage>();image.texture=card.Thumbnail??card.LoadThumbnail?.Invoke()??Resources.Load<Texture2D>("RerunXR/Brand/AppIcon");image.raycastTarget=false;
            var transform=imageObject.GetComponent<RectTransform>();transform.anchoredPosition=new Vector2(-234,y+76);transform.sizeDelta=new Vector2(168,112);
            CropPreview(image,new Vector2(168,112));
            pageObjects.Add(imageObject);
            Label(Short(card.Title??"Recording",44),new Rect(-138,y+90,card.Delete==null?450:362,46));
            Label(card.Status??"",new Rect(-138,y+22,card.Delete==null?450:362,64));
            if(card.Delete!=null)Button("local-delete-"+card.Identity,deletingIdentity==card.Identity?"Confirm":"Delete",new Rect(254,y+44,76,64),card.Delete);
        }
        void OpenInstalled(InstalledRecording recording){if(openInstalledRecording!=null)OpenRecording(cancellation=>openInstalledRecording(recording,cancellation));}
        async void OpenRecording(Func<CancellationToken,Task> open)
        {
            if(busy||open==null)return;openingLocal=true;int version=BeginOperation(TimeSpan.FromMinutes(10));Show("local-library");
            try{await open(operation.Token);if(version==generation){busy=false;SetMessage("Preparing recording…");}}
            catch(OperationCanceledException){}
            catch(Exception error){LastFailure=error;if(version==generation){busy=false;Show("local-library");SetMessage(error.Message);}}
        }
        public void DismissPresented(){openingLocal=false;CloseMenu();}
        public void CancelPendingOpening()=>CancelOpening();
        void CancelOpening(){if(!openingLocal)return;openingLocal=false;AbortOperation();CancelLocalOpening?.Invoke();}
        async void DeleteInstalled(string identity)
        {
            if(busy||deleteInstalledRecording==null)return;int version=BeginOperation();Show("local-library");
            try{await deleteInstalledRecording(identity,operation.Token);if(version==generation){busy=false;deletingIdentity=null;Show("local-library");}}
            catch(OperationCanceledException){}
            catch(Exception error){LastFailure=error;if(version==generation){busy=false;Show("local-library");SetMessage(error.Message);}}
        }
    }
}
