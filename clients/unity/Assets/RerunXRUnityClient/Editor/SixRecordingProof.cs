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
        public static readonly string[] Ids={"go2-moving","aist","pandaset","hocap","openneuro-mri","mast3r-slam"};
        static readonly Dictionary<string,string> SourcePins=new Dictionary<string,string>{
            {"go2-moving","bbdf60b7ccdd1ba9b4062c49b59e45b9c05910835d3350808158230f09713760"},
            {"aist","a7d51b27b1df4f22dcc22b48eced77fe852b32febbde914461476dafed959c85"},
            {"pandaset","a517330420d9923a863bd1862531c35c653fb8e737bf0f9a4fafcabe29ffed7f"},
            {"hocap","b208901744f29b91aad4ab994d7c88dda47fdd6d112ff1150f800628e0dce5e4"},
            {"openneuro-mri","989268004859852fcf94fa632a9283c52586f68cfb3ac4274fa28e9d7561427e"},
            {"mast3r-slam","70b08eaa8698467549d979074f4e668363cc0d00e2d94def13a118a322972f52"},
        };
        static readonly Dictionary<string,string> ManifestPins=new Dictionary<string,string>{
            {"go2-moving","2ad434c159b65c90daff818e47a49ef3ecd701e88b79b85d939bd89d4c836ea8"},
            {"aist","94ae984b559a785be2a01195dde95deda8334d3717aa9906b1bf446404c11973"},
            {"pandaset","2d12224d79941dba8f34c3cbf889931f477ac6bffbec841543813f8c1fdf2459"},
            {"hocap","8c973297f5805b84049fc15b65edd44aae8ffd2ab0424f3b5b27904d1e5e7258"},
            {"openneuro-mri","db661fa62570ecfca32dcb72dc70900c2703046ae3401bec915c3d8a1556f66e"},
            {"mast3r-slam","046a11cdc41751fc8bb21b05d0e4c2b24292b0e5b8a0a6d9c618a1caae7dd828"},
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
