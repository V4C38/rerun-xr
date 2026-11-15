using System;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Presentation.Connectivity
{
    public sealed partial class ConnectWizard
    {
        const string DataCreditsResource="RerunXR/Examples/DataCredits";
        DataCreditsCatalogue dataCredits;
        DataRecordingCredit selectedCredit;
        int creditPage;
        public int DataCreditPageIndex=>creditPage;
        public int DataCreditPageCount{get;private set;}
        public string DataCreditDisplayedText{get;private set;}="";
        static string CreditValue(string value)=>string.IsNullOrWhiteSpace(value)?UiLocalization.Text("Not confirmed"):value;
        public void ShowDataCredits()
        {
            if(!Visible||menuClosing||openingLocal){CancelOpening();Reopen();}
            else SetNarrativeSuppressed(false);
            Show("data-credits");
        }
        public bool ShowRecordingCredit(string id)
        {
            var catalogue=LoadDataCredits();
            if(catalogue==null)return false;
            foreach(var credit in catalogue.recordings)if(credit.id==id){selectedCredit=credit;creditPage=0;Reopen();Show("data-credit");return true;}
            return false;
        }
        DataCreditsCatalogue LoadDataCredits()
        {
            if(dataCredits!=null)return dataCredits;
            var asset=Resources.Load<TextAsset>(DataCreditsResource);
            if(asset==null)return null;
            var parsed=(DataCreditsCatalogue)JsonConvert.DeserializeObject(asset.text,typeof(DataCreditsCatalogue));
            if(parsed==null||parsed.schema!=1||parsed.recordings==null)return null;
            return dataCredits=parsed;
        }
        void DrawDataCredits()
        {
            SetMessage("");
            var catalogue=LoadDataCredits();
            if(catalogue==null){Label(UiLocalization.Text("Data credits are unavailable."),new Rect(-330,40,660,100));return;}
            for(int index=0;index<catalogue.recordings.Length;index++)
            {
                var credit=catalogue.recordings[index];
                Button("data-credit-"+credit.id,credit.title,new Rect(-330,144-index*68,660,60),()=>{selectedCredit=credit;creditPage=0;Show("data-credit");});
            }
            var note=Label(UiLocalization.Text("App code: MIT. Recordings retain their own licences."),new Rect(-330,-316,660,80));note.fontSize=18;
        }
        void DrawDataCredit()
        {
            SetMessage("");
            if(selectedCredit==null){DrawDataCredits();return;}
            var credit=selectedCredit;
            var title=Label(credit.title,new Rect(-330,152,660,72));title.fontSize=24;
            string document=CreditSummary(credit);
            var body=Label("",new Rect(-330,-164,660,304));body.fontSize=20;body.alignment=TextAnchor.UpperLeft;
            body.horizontalOverflow=HorizontalWrapMode.Wrap;body.verticalOverflow=VerticalWrapMode.Overflow;
            body.text=document;UiLocalization.BindFont(body,theme.EnglishBodyFont);
            DataCreditPageCount=1;creditPage=0;body.text=DataCreditDisplayedText=document;
            body.resizeTextForBestFit=true;body.resizeTextMinSize=16;body.resizeTextMaxSize=20;
            if(DataCreditsText.WebLink(credit.source_url))Button("credit-source",UiLocalization.Text("Open source"),new Rect(-330,-316,324,60),()=>Application.OpenURL(credit.source_url));
            if(DataCreditsText.WebLink(credit.license_url))Button("credit-licence",UiLocalization.Text("Open licence"),new Rect(6,-316,324,60),()=>Application.OpenURL(credit.license_url));
        }
        static string CreditSummary(DataRecordingCredit credit)
        {
            string text=UiLocalization.Text("Creator: ")+CreditValue(credit.creator)+"\n\n"+UiLocalization.Text("Data licence: ")+CreditValue(credit.license);
            if(credit.rights?.distribution_cleared!=true)text+="\n"+UiLocalization.Text("Recording permission is pending.");
            if(credit.asset_credits!=null)foreach(var asset in credit.asset_credits)text+="\n\n"+asset.title+" — "+asset.creator+" ("+asset.license+")";
            return text+"\n\n"+UiLocalization.Text("Selected source data and authored presentation. Full original licences, source links and modification notices are included with the recording.");
        }
        static string CreditDocument(DataRecordingCredit credit)
        {
            string document=UiLocalization.Text("Creator: ")+CreditValue(credit.creator)+"\n\n"+
                UiLocalization.Text("Data licence: ")+CreditValue(credit.license)+"\n"+
                (credit.rights?.distribution_cleared==true?"":UiLocalization.Text("Recording permission is pending.")+"\n")+"\n"+
                UiLocalization.Text("Source: ")+CreditValue(credit.source_url)+"\n"+
                UiLocalization.Text("Licence: ")+CreditValue(credit.license_url)+"\n\n"+
                UiLocalization.Text("Changes in this app: ")+(credit.changes??"")+"\n\n"+
                UiLocalization.Text("Original notice")+"\n"+(string.IsNullOrWhiteSpace(credit.original_notice_text)?UiLocalization.Text("No recording-specific notice was supplied."):credit.original_notice_text);
            if(credit.asset_credits!=null)foreach(var asset in credit.asset_credits)
                document+="\n\n"+UiLocalization.Text("Model credits")+"\n"+asset.title+"\n\n"+CreditDocument(asset)+"\n\n"+UiLocalization.Text("Source SHA-256: ")+asset.source_sha256;
            return document;
        }
    }
}
