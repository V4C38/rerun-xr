using System;
using System.Linq;
namespace RerunXR.Presentation.Connectivity
{
    public sealed partial class ConnectWizard
    {
        public string PresentedTitle=>chromeRoot?.GetComponent<RerunPanelChrome>()?.Title?.text??"";
        public bool ShowAssistantPage(string target,string discoveredHostId=null){
            if(target=="close"){CloseMenu();return true;}
            if(target!="home"&&target!="local-library"&&target!="connect"&&target!="settings"&&target!="panels"&&target!="host-recordings")return false;
            Reopen();
            if(discoveredHostId!=null){if(target!="connect")return false;var selected=Discovered.SingleOrDefault(item=>item.Id==discoveredHostId);if(selected==null)return false;host=selected.Origin.Authority;pin="";input="pin";Show("manual");return true;}
            Show(target=="host-recordings"?"recordings":target);return true;
        }
    }
}
