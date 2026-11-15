using System;
using RerunXR.Client;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        object geometryLifetimeOwner;
        RecordingPresentationProfile geometryLifetimeProfile;
        long geometryLifetimeGeneration=long.MinValue;
        string geometryLifetimeSource;
        bool[] geometryLifetimeEligibility=Array.Empty<bool>();

        string GeometryLifetimeSource=>(string)localPackageStore?.Manifest.Metadata["source_sha256"];

        // Temporal admission is independent of the user's visibility choices.
        // In particular, seeking/looping before a recorded pose must not render
        // an authored child at the identity transform or disable its browser row.
        internal bool SourceGeometryAvailable(SceneEntity entity)
        {
            var profile=ActivePresentationProfile;
            if(profile.GeometryLifetimes.Count==0||profile.SourceSha256!=GeometryLifetimeSource)return true;
            string path=(string)entity.Parameters?["entity_path"];
            foreach(var lifetime in profile.GeometryLifetimes)
                if(lifetime.Path==path)
                    return Session?.Scene.Cursor.HasValue==true&&lifetime.Contains(Session.Scene.Timeline,Session.Scene.Cursor.Value);
            return true;
        }

        void ObserveSourceGeometryLifetimes()
        {
            if(Session==null){geometryLifetimeOwner=null;geometryLifetimeProfile=null;geometryLifetimeEligibility=Array.Empty<bool>();return;}
            var profile=ActivePresentationProfile;
            var lifetimes=profile.GeometryLifetimes;
            string source=GeometryLifetimeSource;
            bool changed=!ReferenceEquals(geometryLifetimeOwner,Session)||!ReferenceEquals(geometryLifetimeProfile,profile)||geometryLifetimeGeneration!=Session.SourceGeneration||geometryLifetimeSource!=source||geometryLifetimeEligibility.Length!=lifetimes.Count;
            if(geometryLifetimeEligibility.Length!=lifetimes.Count)geometryLifetimeEligibility=new bool[lifetimes.Count];
            bool qualified=profile.SourceSha256==source;
            for(int i=0;i<lifetimes.Count;i++){
                bool eligible=!qualified||Session.Scene.Cursor.HasValue&&lifetimes[i].Contains(Session.Scene.Timeline,Session.Scene.Cursor.Value);
                if(geometryLifetimeEligibility[i]!=eligible)changed=true;
                geometryLifetimeEligibility[i]=eligible;
            }
            geometryLifetimeOwner=Session;geometryLifetimeProfile=profile;geometryLifetimeGeneration=Session.SourceGeneration;geometryLifetimeSource=source;
            if(!changed)return;
            // A lifetime boundary may change membership without changing source
            // payloads. Rebuild renderer fronts and reject outstanding old picks.
            dirty=true;meshMembershipDirty=true;rendererChangeRevision=selectionRevision=-1;CancelPickInput();
        }
    }
}
