#!/usr/bin/python3
"""Build small dependency-using projects to check external output/cache placement.

Run through scripts/dev run. These are setup probes, not product milestones.
"""
import argparse
import json
import os
from pathlib import Path
import subprocess


def run(command):
    print("Running:", " ".join(map(str, command)), flush=True)
    subprocess.run(list(map(str, command)), check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("kind", choices=["rust", "dotnet", "unity"])
    args = parser.parse_args()
    root = Path(os.environ["RERUN_XR_DEVELOPMENT_ROOT"])
    mount = root.parent
    assert os.path.ismount(mount), "Run through scripts/dev run"
    probe = root / "Temporary/storage-smoke" / args.kind
    probe.mkdir(parents=True, exist_ok=True)
    outputs = root / "Builds/storage-smoke"
    outputs.mkdir(exist_ok=True)
    if args.kind == "rust":
        (probe / "src").mkdir(exist_ok=True)
        (probe / "Cargo.toml").write_text('''[package]
name = "rerun-xr-storage-smoke"
version = "0.1.0"
edition = "2024"

[dependencies]
serde_json = "=1.0.145"
''')
        (probe / "src/main.rs").write_text('''fn main() {
    let message = serde_json::json!({"protocol": "rerun-xr/1"});
    assert_eq!(message["protocol"], "rerun-xr/1");
    println!("external Rust smoke: {}", message);
}
''')
        run(["cargo", "run", "--manifest-path", probe / "Cargo.toml"])
        assert (Path(os.environ["CARGO_TARGET_DIR"]) / "debug/rerun-xr-storage-smoke").is_file()
        assert any((Path(os.environ["CARGO_HOME"]) / "registry/src").glob("*/serde_json-1.0.145"))
        assert not (probe / "target").exists()
    elif args.kind == "dotnet":
        project = probe / "StorageSmoke.csproj"
        project.write_text('''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net9.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="Newtonsoft.Json" Version="13.0.3" /></ItemGroup>
</Project>
''')
        (probe / "Program.cs").write_text('''using System;
using Newtonsoft.Json.Linq;
var message = JObject.Parse("{\\"protocol\\":\\"rerun-xr/1\\"}");
if ((string)message["protocol"] != "rerun-xr/1") throw new Exception("JSON round trip failed");
Console.WriteLine("external .NET smoke: " + message.ToString());
''')
        artifacts = root / "Builds/dotnet"
        run(["dotnet", "build", project, "--artifacts-path", artifacts])
        binary = artifacts / "bin/StorageSmoke/debug/StorageSmoke.dll"
        run(["dotnet", binary])
        assert (Path(os.environ["NUGET_PACKAGES"]) / "newtonsoft.json/13.0.3").is_dir()
        assert (artifacts / "obj/StorageSmoke").is_dir()
        assert not (probe / "bin").exists() and not (probe / "obj").exists()
    else:
        config = json.loads((Path.home() / ".config/rerun-xr/workspace.json").read_text())
        editor = root / "Applications/Unity" / config["unity_version"] / "Unity.app/Contents/MacOS/Unity"
        assert editor.is_file(), "Unity installation is not finished"
        if not (probe / "ProjectSettings/ProjectVersion.txt").is_file():
            run([editor, "-batchmode", "-nographics", "-quit", "-createProject", probe,
                 "-logFile", outputs / "unity-create.log"])
        scripts = probe / "Assets/Editor"
        scripts.mkdir(parents=True, exist_ok=True)
        (scripts / "StorageSmokeBuild.cs").write_text('''using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class StorageSmokeBuild {
    public static void Android() {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects);
        GameObject.CreatePrimitive(PrimitiveType.Cube);
        EditorSceneManager.SaveScene(scene, "Assets/StorageSmoke.unity");
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android, "com.rerunxr.storagesmoke");
        var output = Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"), "storage-smoke/unity");
        Directory.CreateDirectory(output);
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/StorageSmoke.unity" },
            Path.Combine(output, "rerun-xr-storage-smoke.apk"), BuildTarget.Android, BuildOptions.Development);
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Android storage smoke build failed");
    }
}
''')
        run([editor, "-batchmode", "-nographics", "-quit", "-projectPath", probe,
             "-buildTarget", "Android", "-executeMethod", "StorageSmokeBuild.Android",
             "-logFile", outputs / "unity-build.log"])
        assert (outputs / "unity/rerun-xr-storage-smoke.apk").is_file()
    print(args.kind + " storage smoke passed", flush=True)


if __name__ == "__main__":
    main()
