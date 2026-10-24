using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;
using RerunXR.Client.Replay;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    /// <summary>The real local backend with an exact injected clock, without menu or input automation.</summary>
    public static class LocalClockPresentationVerification
    {
        sealed class ManualClock:IReplayTimeSource {public long Ticks{get;set;}public long Frequency=>1_000_000_000;}
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException("Local clock presentation: "+why);}
        static readonly BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        static void Observe(WorkspacePresenter presenter,string name)=>typeof(WorkspacePresenter).GetMethod(name,Private).Invoke(presenter,null);
        public static async void Run()
        {
            string output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"local-clock-presentation");Directory.CreateDirectory(output);
            GameObject root=null;
            try
            {
                string package=Environment.GetEnvironmentVariable("RERUN_XR_TEST_PACKAGE");
                byte[] bytes=File.ReadAllBytes(Path.Combine(package,"manifest.json"));
                var metadata=PackageManifest.ParseObject(bytes);
                var manifest=new PackageManifest(bytes,new HashSet<string>(((JArray)metadata["required_features"]).Values<string>()));
                using var store=new LocalPackageStore(package,manifest);
                await store.VerifyAsync(CancellationToken.None);
                using var session=new RerunXRSession();var clock=new ManualClock();
                await session.OpenLocalAsync(store,CancellationToken.None,clock,true);
                var front=session.PendingLocalFrame;
                session.MarkPresented(session.SceneRevision);
                var bounds=session.ActiveTimeline.Bounds;
                Need(session.ActiveTimeline.time_type=="temporal"&&bounds.End>bounds.Start,"requires a temporal interval");
                Need(front.NextCursor==null,"fixture must retain one unchanged coherent presentation across the interval");
                root=new GameObject("Local clock presentation verification");
                var presenter=root.AddComponent<WorkspacePresenter>();
                var sessionField=typeof(WorkspacePresenter).GetField("<Session>k__BackingField",Private);
                Need(sessionField!=null,"session backing field missing");sessionField.SetValue(presenter,session);
                Observe(presenter,"ObserveTimelinePresentation");
                long revision=session.SceneRevision;
                await session.SetPlayingAsync(true,CancellationToken.None);
                clock.Ticks=(bounds.End-bounds.Start)/4;session.PumpLocalClock();
                long first=session.Timeline.Current.t;
                Need(first>bounds.Start&&session.LocalPresentationCoversCursor&&!session.LocalBuffering,"manual clock did not advance inside its front");
                Observe(presenter,"ObserveLocalClockPresentation");
                Need(presenter.TimelinePresentedCursor==first&&presenter.TimelinePresentedName==session.ActiveTimeline.name,"displayed cursor stayed at the scene anchor");
                Need(session.SceneRevision==revision&&session.Scene.Cursor==bounds.Start,"clock-only observation reconstructed or changed the immutable scene");

                var lane=(TimelineSeekRequests)typeof(WorkspacePresenter).GetField("seekRequests",Private).GetValue(presenter);
                long target=bounds.Start+(bounds.End-bounds.Start)*3/4;
                lane.Enqueue(session.ActiveTimeline.name,target,true,false);Need(lane.TryDispatch(0,out var dispatched,revision),"seek lane did not dispatch");lane.CommandCompleted(dispatched.Id);
                clock.Ticks+=(bounds.End-bounds.Start)/8;session.PumpLocalClock();
                Observe(presenter,"ObserveLocalClockPresentation");
                Need(presenter.TimelinePresentedCursor==first&&presenter.TimelineSeekPending,"clock update completed an unpresented seek");
                lane.Reset();
                await session.SeekAsync(session.ActiveTimeline.name,target,CancellationToken.None,false);
                Need(session.LocalBuffering,"explicit candidate was not buffered before presentation");
                Observe(presenter,"ObserveLocalClockPresentation");
                Need(presenter.TimelinePresentedCursor==first,"buffered candidate became presented early");
                session.MarkPresented(session.SceneRevision);Observe(presenter,"ObserveTimelinePresentation");
                Need(presenter.TimelinePresentedCursor==target,"exact committed seek did not publish");

                revision=session.SceneRevision;await session.SetPlayingAsync(true,CancellationToken.None);clock.Ticks+=bounds.End-bounds.Start;session.PumpLocalClock();
                Observe(presenter,"ObserveLocalClockPresentation");
                Need(session.Timeline.Current.t==bounds.End&&session.Timeline.Current.mode=="paused"&&presenter.TimelinePresentedCursor==bounds.End,"end pause did not update the covered presented clock");
                Need(session.SceneRevision==revision,"end clock required a redundant scene rebuild");
                await session.StopLocalQueriesAsync();Need(store.ReservedReadBytes==0,"shutdown retained file reads");
                sessionField.SetValue(presenter,null);
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=true,package_identity=manifest.Identity,clock_only_no_reconstruction=true,covered_cursor_advances=true,pending_seek_not_completed=true,buffered_candidate_not_presented=true,exact_committed_seek=true,exact_end_paused=true,hardware_verified=false},Formatting.Indented));
                Debug.Log("RERUN_XR_LOCAL_CLOCK_PRESENTATION_PASS");EditorApplication.Exit(0);
            }
            catch(Exception error)
            {
                File.WriteAllText(Path.Combine(output,"verification.json"),JsonConvert.SerializeObject(new{passed=false,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);
            }
        }
    }
}
