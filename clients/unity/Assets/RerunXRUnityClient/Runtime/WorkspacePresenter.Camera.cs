using System;
using System.Linq;
using System.IO;
using System.Globalization;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        JObject SourceCamera(PresentationKey key)
        {
            var entity=Session?.Scene.Representations.FirstOrDefault(value=>value.Key.Equals(key));if(entity==null)return null;
            var path=(string)entity.Parameters["camera_path"]??(string)entity.Parameters["entity_path"];
            return Session.Scene.Pinholes.OfType<JObject>().FirstOrDefault(value=>value["entity_path"]?.Type==JTokenType.String&&((string)value["entity_path"]==path||(value["image_entity_idx"] is JArray linked&&linked.Count<=1024&&linked.Any(id=>id.Type==JTokenType.Integer&&uint.TryParse(id.ToString(),NumberStyles.None,CultureInfo.InvariantCulture,out var index)&&index==key.EntityIndex))));
        }
        internal void CameraUnavailable(string reason){Status="Camera view unavailable: "+reason;}
        public bool CameraAvailable(PresentationKey key)=>SourceCamera(key)!=null;
        public void LookThroughCamera(PresentationKey key)
        {
            if(Session==null||!Ready||Loading)return;
            var entity=Session.Scene.Representations.FirstOrDefault(value=>value.Key.Equals(key));
            if(entity==null||WorkspacePanels?.SourceVisible(key.EntityIndex)==false)return;
            var path=(string)entity.Parameters["camera_path"]??(string)entity.Parameters["entity_path"];
            var pinhole=SourceCamera(key);
            if(pinhole!=null)path=(string)pinhole["entity_path"];
            try{
                if(pinhole==null)throw new InvalidDataException("No delivered calibrated pinhole for this source");
                CameraProjection.Read(pinhole["projection"]);
                points.SpatialViews?.OpenLookThrough(key,path);
                SetSelection(key);
            }
            catch(InvalidDataException error){Status="Camera view unavailable: "+error.Message;}
        }
    }
}
