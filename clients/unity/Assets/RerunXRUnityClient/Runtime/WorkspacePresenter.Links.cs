using System;
using System.Threading.Tasks;
using RerunXR.Client;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        public PlaybackLinkPanel LinkPanel{get;private set;}
        void InitializeLinks()
        {
            LinkPanel=gameObject.AddComponent<PlaybackLinkPanel>();LinkPanel.Initialize(theme,motion);
            LinkPanel.JoinRequested+=(group,desktop,authority)=>LinkAction(true,group,desktop,authority);
            LinkPanel.LeaveRequested+=()=>LinkAction(false,null,false,false);
        }
        async void LinkAction(bool join,string group,bool desktop,bool authority)
        {
            var session=Session;if(session==null||lifetime==null)return;
            try{if(join)await session.Links.JoinAsync(group,desktop,authority,lifetime.Token);else await session.Links.LeaveAsync(lifetime.Token);}
            catch(OperationCanceledException){}
            catch(Exception error){if(Session==session)LinkPanel.SetStatus(true,error.Message);}
        }
        void ConfigureLinks(RerunXRSession session)
        {
            session.Links.Changed+=()=>{
                if(Session!=session)return;var linked=session.Links.Current;
                LinkPanel.SetStatus(session.Links.Available,linked.HasValue?"Linked: "+linked.Value.Group+" · "+(linked.Value.Mode?.ToString()??"desktop cursor only")+" "+linked.Value.Speed+"×":session.Links.Reason??"Not linked · explicit join required");
            };
        }
    }
}
