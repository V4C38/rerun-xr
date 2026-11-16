#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    // Independent pins: retaining an old example ID does not qualify its replacement.
    public static class SixRecordingProof
    {
        public static readonly string[] Ids={"go2-moving","ur5-hanoi","nuscenes","hocap","openneuro-mri","mast3r-slam"};
        static readonly Dictionary<string,string> SourcePins=new Dictionary<string,string>{
            {"go2-moving","efba185b5e3f49c20a4f464c68c629553ce24e167420b72b79bd9b6b71bee614"},
            {"ur5-hanoi","2e6d40ac15c80e6ceb3ae78788f34df10ea159c5608669b9c08410bb90c60ec0"},
            {"nuscenes","92603b3a6507141af3e9de1bbf8779efcb574ae07f849d1eec37888adc49b4e5"},
            {"hocap","f268f4e39ffcfce345ff00d505952842b042514d8152021be47a579134ea312a"},
            {"openneuro-mri","1c23af46415586a85ce8d5ffd139c3d025b9765282cb486c0072dfffffd9dbe8"},
            {"mast3r-slam","70b08eaa8698467549d979074f4e668363cc0d00e2d94def13a118a322972f52"},
        };
        static readonly Dictionary<string,string> ManifestPins=new Dictionary<string,string>{
            {"go2-moving","debac1c8f7c21c319dcf7f158b56a04bd6b126fb57b75b19a14a05a8edc76247"},
            {"ur5-hanoi","a03584a1f021770e507dcd0189d51f8d927b744aeadf63feb05fc4a590a19799"},
            {"nuscenes","08ebdbe44493a25574a6cdcd0e19fd9af6ee1a16af7e008ea6c0c68b47ae7f83"},
            {"hocap","8bca58fbd2544f22f888b1292d3cd4e4cefdd36b296f65d05d98007be13c7a92"},
            {"openneuro-mri","7d4c6b073f7e8d8a716ca0d7c656ddf8a1e0381ee6c65ea51e8b9f6c5196b7d5"},
            {"mast3r-slam","9ad75c59d861a0810f1af56a40553343e773ade56a2699218926ff5c6a6eed2b"},
        };
        public static void RequireBound(WorkspacePresenter presenter,string id)
        {
            if(!SourcePins.TryGetValue(id,out var pin)||presenter.ActiveExampleId!=id||presenter.LocalPackageIdentity!=ManifestPins[id])
                throw new InvalidOperationException("Replacement source/package binding failed: "+id+" "+presenter.LocalPackageIdentity);
            var catalogue=JObject.Parse(Resources.Load<TextAsset>("RerunXR/Examples/index").text);
            var row=((JArray)catalogue["recordings"]).OfType<JObject>().Single(entry=>(string)entry["id"]==id);
            if((string)row["source_sha256"]!=pin||(string)row["manifest_sha256"]!=presenter.LocalPackageIdentity)throw new InvalidOperationException("Catalogue differs from source-qualified preview: "+id);
        }
    }
}
#endif
