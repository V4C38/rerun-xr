# Android development builds

`WalkingSkeletonBuild.Build` keeps `BuildOptions.Development` and uses
`Il2CppCompilerConfiguration.Release` for the generated C++ code. The previous
compiler setting is restored in `finally`, together with signing settings, even
when validation or the build fails. The build logs the effective requested
configuration as `RERUN_XR_ANDROID_BUILD`.

These settings control different behavior. Unity documents that Release C++
compilation enables optimizations and reduces native binary size. Development
player builds keep `Debug.isDebugBuild == true`, the Profiler, and the existing
local preview-package admission. No package validation or replay fidelity policy
changes. Unity's Android CPU profiling guide explicitly recommends combining
Release C++ configuration with Development Build.

The resulting APK size and actual native library must be checked after building;
this setting does not guarantee a particular size reduction. Preserve any
separate native symbols package as diagnostic evidence. It is not replay content.

Incremental Android packaging can retain holes from replaced ZIP entries.
`scripts/compact-development-apk.py --apk <apk> --build-tools <SDK/build-tools/version>`
streams a compact archive, aligns it and signs it with the existing Android debug
key. It rejects non-development or multiple signers and verifies every application
payload, the original certificate, the new signature and alignment before replacing
the input. Signing metadata is the only permitted logical entry change. Its adjacent
`.compaction.json` binds both artifact hashes. Run the package and size guards on the
compacted artifact; keep the original Unity build receipt alongside the postprocess
receipt. This changes neither replay content nor package qualification.

Official references:

- [Unity 6 SetIl2CppCompilerConfiguration](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/PlayerSettings.SetIl2CppCompilerConfiguration.html)
- [Unity 6 Release compiler configuration](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Il2CppCompilerConfiguration.Release.html)
- [Unity 6 Debug.isDebugBuild](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Debug-isDebugBuild.html)
- [Unity 6 BuildOptions.Development](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/BuildOptions.Development.html)
- [Unity Android CPU profiling configuration](https://learn.unity.com/tutorial/profiling-cpu-performance-in-android-builds-with-android-studio?language=en)
