using System;
using RerunXR.Client;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        internal TensorResidency StageTensorResources=>TensorResources??(TensorResources=new TensorResidency());
        internal VolumeResidency EnsureLocalVolumeResidency(RerunXRSession session,long budget)
        {
            if(volumes==null||volumeUpload==null)throw new NotSupportedException("Volume GPU presentation is unavailable");
            bool large=session.IsLocal&&session.SupportsDataFeature("large_volume_f16");
            var residency=points.Residency.ConfigureVolumes(volumeUpload,budget,large);
            if(volumes.Residency==null)volumes.Initialize(residency);
            VolumeGpuBytes=budget;return residency;
        }
    }
}
