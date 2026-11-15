using System.Linq;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        // The unfiltered actionable catalogue is also the browser's admission authority.
        // A model reference is resolved by AssistantPresentationAdapter, never accepted as a raw ID.
        internal bool AssistantCanSetSourceVisibility(uint entity)
            =>Ready&&Session!=null&&WorkspacePanels!=null&&Onboarding?.Restricted!=true&&
              ActionableEntityDescriptor.Build(PresentationEntities(),Session.Recording).Any(row=>row.Key.EntityIndex==entity);
        internal bool AssistantSourceVisibilityMayPresent=>AssistantContentVisible&&motion.Interactive&&!motion.MenuSuspended&&motion.MenuVisibility>=.999f;
        internal bool AssistantSourceVisibilityPresented(uint entity,bool visible)
        {
            if(!AssistantCanSetSourceVisibility(entity)||WorkspacePanels.SourceVisible(entity)!=visible)return false;
            if(!visible)return !WorkspacePanels.RetainSourcePresentation(entity);
            // Rendering admission follows the same actual source-bound visibility/bounds
            // checks as source highlighting. A hidden menu/view cannot prove presentation.
            return AssistantSourceVisibilityMayPresent&&TryAssistantSourceBounds(entity,out var bounds)&&AssistantBoundsInView(bounds);
        }
    }
}
