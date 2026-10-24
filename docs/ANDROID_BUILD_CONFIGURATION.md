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

Official references:

- [Unity 6 SetIl2CppCompilerConfiguration](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/PlayerSettings.SetIl2CppCompilerConfiguration.html)
- [Unity 6 Release compiler configuration](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Il2CppCompilerConfiguration.Release.html)
- [Unity 6 Debug.isDebugBuild](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Debug-isDebugBuild.html)
- [Unity 6 BuildOptions.Development](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/BuildOptions.Development.html)
- [Unity Android CPU profiling configuration](https://learn.unity.com/tutorial/profiling-cpu-performance-in-android-builds-with-android-studio?language=en)
