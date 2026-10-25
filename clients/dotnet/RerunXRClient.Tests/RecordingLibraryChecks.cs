using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;

static class RecordingLibraryChecks
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    public static async Task Run(string parent, string source, byte[] bytes, HashSet<string> supported)
    {
        string root = Path.Combine(parent, "library");
        RecordingCatalogueChecks.Run(bytes,supported);
        var manifest = new PackageManifest(bytes, supported);
        var library = new RecordingLibrary(root, supported);
        int downloads = 0;
        using var cancel = new CancellationTokenSource();
        async Task Download(PackageFileEntry file, string destination, CancellationToken token)
        {
            downloads++;
            if (downloads == 2) { cancel.Cancel(); token.ThrowIfCancellationRequested(); }
            await File.WriteAllBytesAsync(destination, await File.ReadAllBytesAsync(Path.Combine(source, file.Path), token), token);
        }
        try { await library.InstallAsync(bytes, manifest.Identity, Download, cancel.Token); throw new Exception("Canceled installation completed"); }
        catch (OperationCanceledException) { }
        Check(library.List().Count == 0, "Partial package appeared offline");
        int resumed = 0;
        var installed = await library.InstallAsync(bytes, manifest.Identity, async (file, target, token) => {
            resumed++; await File.WriteAllBytesAsync(target, await File.ReadAllBytesAsync(Path.Combine(source, file.Path), token), token);
        }, default);
        Check(resumed == manifest.Files.Count - 1, "Verified interrupted download was fetched again");
        Check(library.List().Single().Manifest.Identity == manifest.Identity, "Installed identity changed");
        Check(File.ReadAllBytes(Path.Combine(installed.Path, "manifest.json")).SequenceEqual(bytes), "Manifest bytes changed");
        string resumeFile=Path.Combine(root,".resume-"+manifest.Identity+".json");
        string resumeTimeline=manifest.Timelines.First();
        library.SaveResume(manifest.Identity,new RecordingResumeState(resumeTimeline,long.MinValue,.5));
        var resume=new RecordingLibrary(root,supported).ReadResume(manifest.Identity);
        Check(resume!=null&&resume.Cursor==long.MinValue&&resume.Timeline==resumeTimeline&&resume.Speed==.5,"Resume preferences lost exact i64 state on restart");
        library.SaveResume(manifest.Identity,new RecordingResumeState(resumeTimeline,long.MaxValue,2));
        Check(library.ReadResume(manifest.Identity)!.Cursor==long.MaxValue&&library.ReadResume(manifest.Identity)!.Speed==2,"Atomic replacement lost exact cursor/speed");
        foreach (double speed in new[] { .5, 1, 2, 3, 5, 10 })
        {
            library.SaveResume(manifest.Identity,new RecordingResumeState(resumeTimeline,long.MaxValue,speed));
            Check(new RecordingLibrary(root,supported).ReadResume(manifest.Identity)?.Speed==speed,"Resume lost selectable playback speed");
        }
        try{new RecordingResumeState(resumeTimeline,0,4);throw new Exception("Unsupported resume speed accepted");}catch(ArgumentOutOfRangeException){}
        Check(library.ReadResume(new string('0',64))==null,"Another package inherited resume preferences");
        try{library.SaveResume(manifest.Identity,new RecordingResumeState("not-exported",0,1));throw new Exception("Unknown resume timeline saved");}catch(ArgumentException){}
        Check(library.ReadResume(manifest.Identity)!.Cursor==long.MaxValue,"Rejected resume changed previous preferences");
        File.WriteAllText(resumeFile,"{broken");Check(library.ReadResume(manifest.Identity)==null,"Corrupt preferences prevented default opening");
        File.WriteAllText(resumeFile,new JObject{["schema"]=1,["identity"]=new string('0',64),["timeline"]=resumeTimeline,["cursor"]="1",["speed"]=1}.ToString());
        Check(library.ReadResume(manifest.Identity)==null,"Resume identity mismatch accepted");
        File.WriteAllText(resumeFile,new string('x',32769));Check(library.ReadResume(manifest.Identity)==null,"Oversized resume metadata read");
        library.SaveResume(manifest.Identity,new RecordingResumeState(resumeTimeline,0,1));
        Check(File.ReadAllBytes(Path.Combine(installed.Path,"manifest.json")).SequenceEqual(bytes),"Resume changed immutable package manifest");
        var incompatible = new RecordingLibrary(root, new HashSet<string>());
        Check(!incompatible.List().Single().Compatible, "Incompatible installation disappeared or was labelled compatible");
        try { using var pin = incompatible.Pin(manifest.Identity); throw new Exception("Incompatible installation pinned"); }
        catch (InvalidDataException) { }
        using (library.Pin(manifest.Identity))
        {
            try { await new RecordingLibrary(root, supported).DeleteAsync(manifest.Identity, default); throw new Exception("Open recording deleted through a second library handle"); }
            catch (InvalidOperationException) { }
        }
        await library.InstallAsync(bytes, manifest.Identity, (_, _, _) => throw new Exception("Installed files redownloaded"), default);
        await library.DeleteAsync(manifest.Identity, default);
        Check(library.List().Count == 0, "Deleted recording retained");
        Check(!File.Exists(resumeFile)&&library.ReadResume(manifest.Identity)==null,"Deleted package retained resume state");
        try {
            await library.InstallAsync(bytes, manifest.Identity, (file, target, _) => {
                File.WriteAllBytes(target, new byte[file.Length]); return Task.CompletedTask;
            }, default);
            throw new Exception("Corrupt download installed");
        } catch (InvalidDataException) { }
        Check(library.List().Count == 0, "Corrupt installation became visible");
        try {
            await library.InstallAsync(bytes, manifest.Identity, (_, _, _) => throw new Exception("Downloaded despite no space"), default, availableBytes: () => 0);
            throw new Exception("Storage shortage ignored");
        } catch (IOException) { }
        var incomplete = JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes)); incomplete["complete"] = false;
        byte[] diagnostic = System.Text.Encoding.UTF8.GetBytes(incomplete.ToString());
        var diagnosticManifest = new PackageManifest(diagnostic, supported);
        try {
            await library.InstallAsync(diagnostic, diagnosticManifest.Identity, (_, _, _) => throw new Exception("Incomplete export downloaded"), default);
            throw new Exception("Incomplete export installed");
        } catch (InvalidDataException) { }
        var broken = JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));
        var step = manifest.Files.Values.Single(f => f.Path.Contains("steps-"));
        byte[] badSteps = File.ReadAllBytes(Path.Combine(source, step.Path));
        badSteps.AsSpan(32, 8).CopyTo(badSteps.AsSpan(40, 8));
        ((JArray)broken["files"]!).Single(f => (uint)f["id"]! == step.Id)["sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(badSteps)).ToLowerInvariant();
        byte[] brokenBytes = System.Text.Encoding.UTF8.GetBytes(broken.ToString());
        var brokenManifest = new PackageManifest(brokenBytes, supported);
        try {
            await library.InstallAsync(brokenBytes, brokenManifest.Identity, async (file, target, token) => {
                await File.WriteAllBytesAsync(target, file.Id == step.Id ? badSteps : await File.ReadAllBytesAsync(Path.Combine(source, file.Path), token), token);
            }, default);
            throw new Exception("Checksum-valid malformed index installed");
        } catch (InvalidDataException) { }
        Check(library.List().Count == 0, "Malformed indexes became available offline");
        Console.WriteLine("PASS: atomic offline installations, cancellation/resume, pinned deletion, storage admission and corruption rejection");
    }
}
