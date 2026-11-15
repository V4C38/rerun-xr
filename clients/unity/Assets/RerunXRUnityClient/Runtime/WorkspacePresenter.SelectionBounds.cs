using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        /// <summary>Only geometry actually drawn in the workspace can own its world-space selection box.
        /// A raster panel can retain an original image_plane descriptor even when that plane is hidden.</summary>
        internal bool TryGetPresentedSelectionBounds(PresentationKey key,out Bounds bounds)
        {
            bounds=default;
            uint hero=points?.SpatialViews?.HeroView??0;
            if(Session==null||key.ViewId!=hero||WorkspacePanels!=null&&!WorkspacePanels.VisibleViews.Contains(hero))return false;
            bool drawn=Session.Scene.Representations.Any(entity=>entity.Key.Equals(key)&&SourceGeometryAvailable(entity)&&
                SelectionBoundsGeometry(entity.kind,entity.Parameters["image_plane"] is JArray&&(bool?)entity.Parameters["plane_visible"]!=false,
                    entity.Parameters["cloud_reason"]==null||entity.Parameters["cloud_reason"].Type==JTokenType.Null));
            return drawn&&TryGetSourceBounds(key.EntityIndex,out bounds);
        }
        internal static bool SelectionBoundsGeometry(string kind,bool imagePlaneVisible,bool depthCloudAvailable)
        {
            switch(kind){
                case "image":return imagePlaneVisible;
                case "depth":return depthCloudAvailable;
                case "points":case "lines":case "skeleton":case "mesh":case "instances":case "voxel_grid":case "grid":case "splats":case "volume":return true;
                default:return false;
            }
        }
    }
}
