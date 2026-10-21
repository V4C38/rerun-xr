using RerunXR.Client;
static class PointHighlightChecks
{
 public static void Run()
 {
  var state=new PointHighlightState();var a=new PresentationKey(0,42);var sharedSourcePeer=new PresentationKey(7,42);var differentSourceSameBlob=new PresentationKey(0,99);
  void Need(bool value,string reason){if(!value)throw new Exception(reason);}
  state.Hover(a,10);Need(state.Index(a,10)==1&&state.Index(sharedSourcePeer,10)==0&&state.Index(differentSourceSameBlob,10)==0,"Hover leaked from view/source identity");
  state.Select(sharedSourcePeer);Need(state.Index(a,10)==2&&state.Index(sharedSourcePeer,10)==2&&state.Index(differentSourceSameBlob,10)==0,"Linked selection did not use original source identity");
  state.Select(null);Need(state.Index(a,10.61)==0,"Hover survived its bounded lifetime");state.Hover(a,20);state.ClearHover();Need(state.Index(a,20)==0,"Hidden/seek pointer cancellation retained hover");
  state.Select(a);state.Hover(sharedSourcePeer,30);state.Reset();Need(state.Index(a,30)==0&&state.Index(sharedSourcePeer,30)==0,"Source switch retained selection/hover");
  for(int i=0;i<10000;i++){state.Select(i%2==0?a:differentSourceSameBlob);state.Hover(sharedSourcePeer,i);Need(state.Index(sharedSourcePeer,i)==(i%2==0?2:1),"Repeated/reverse identity state changed");}state.Reset();
  Console.WriteLine("POINT_HIGHLIGHT_SOURCE_VIEW_SHARED_BLOB_POSE_IDENTITY_TTL_RESET_PASS");
 }
}
