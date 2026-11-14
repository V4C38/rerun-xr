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
            {"go2-moving","0634afa8e2d9844154a2022230556812e97dc4a970f01b1c106de5d33be01992"},
            {"ur5-hanoi","2e6d40ac15c80e6ceb3ae78788f34df10ea159c5608669b9c08410bb90c60ec0"},
            {"nuscenes","92603b3a6507141af3e9de1bbf8779efcb574ae07f849d1eec37888adc49b4e5"},
            {"hocap","f268f4e39ffcfce345ff00d505952842b042514d8152021be47a579134ea312a"},
            {"openneuro-mri","1c23af46415586a85ce8d5ffd139c3d025b9765282cb486c0072dfffffd9dbe8"},
            {"mast3r-slam","70b08eaa8698467549d979074f4e668363cc0d00e2d94def13a118a322972f52"},
        };
        static readonly Dictionary<string,string> ManifestPins=new Dictionary<string,string>{
            {"go2-moving","4163902a92046b5918ec5cd6d21f415e9b87a189ab5c9ce35587925d00551872"},
            {"ur5-hanoi","2bff207210c35a978c04e75073de0bfbcf6c958aed5b1894662b3a9191ebc719"},
            {"nuscenes","405dcc164291d586db5d61523e1878711551843b86b7283d5204651f9f2f8a9a"},
            {"hocap","ced7947b083ba11b1acac77559a9c20bfc1603bcf296565d48a9b3e24f76e832"},
            {"openneuro-mri","7d4c6b073f7e8d8a716ca0d7c656ddf8a1e0381ee6c65ea51e8b9f6c5196b7d5"},
            {"mast3r-slam","a03863828922097985d170821442532ff61005de6231dad2d01f3f40f97b9b09"},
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
