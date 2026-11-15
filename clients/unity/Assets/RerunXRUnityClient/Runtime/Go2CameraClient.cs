using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Connectivity;
using UnityEngine;
using UnityEngine.XR.OpenXR;
namespace RerunXR.Presentation
{
    /// <summary>One request in flight, then an acknowledgement cooldown and a5Hz capture bound.
    /// Capture cadence alone cannot bound host arrival cadence when an earlier TLS write was delayed.</summary>
    public sealed class Go2CameraUploadPacer
    {
        public const double MinimumCaptureIntervalSeconds=.2,ReplyCooldownSeconds=.185;
        double lastStarted=double.NegativeInfinity;
        public bool InFlight{get;private set;}
        public double NotBefore{get;private set;}=double.NegativeInfinity;
        public bool CanSubmit(double now)=>!InFlight&&now>=NotBefore;
        public bool TryBegin(double now){if(!CanSubmit(now))return false;InFlight=true;lastStarted=now;return true;}
        public void ObserveReply(double receivedAt){InFlight=false;NotBefore=Math.Max(lastStarted+MinimumCaptureIntervalSeconds,receivedAt+ReplyCooldownSeconds);}
        public void Reset(){InFlight=false;NotBefore=lastStarted=double.NegativeInfinity;}
    }
    /// <summary>Camera traffic shares paired TLS trust, with its own bounded socket so Stop never queues behind pixels.</summary>
    public sealed class Go2CameraClient:MonoBehaviour
    {
        RerunXRSession session;Go2RobotOutlinePresenter outline;Go2CameraCapture capture;CameraCaptureFeature trackingFeature;
        bool localTrackingValid;ulong localTrackingGeneration;
        WebSocket socket;CancellationTokenSource lifetime;
        string ticket;ulong source,reacquisition;int connectionGeneration;
        bool connecting,paused;readonly Go2CameraUploadPacer uploadPacer=new Go2CameraUploadPacer();bool focused=true;double sentAt,retryAt;
        Go2CameraFrame pending;
        double captureNotBefore=double.NegativeInfinity;
        RerunXRSession fenceOwner;ulong fenceSource,fenceReacquisition,fenceTracking;bool fenceEligible;
        string statusCode="Camera not connected";
        public string Status=>Go2CameraStatusCopy.Message(statusCode);
        public string DetectorDiagnostic=>session?.Go2Demo.DetectorReason;
        public bool ReadyForCameraFrame=>socket?.State==WebSocketState.Open&&uploadPacer.CanSubmit(Time.realtimeSinceStartupAsDouble)&&localTrackingValid&&session?.Go2Demo.OutlineEligible==true;
#if UNITY_EDITOR
        public bool FixtureFramesForVerification{get;set;}
        JObject lastObservation;long submittedFrames,qualifiedFrames;readonly JArray observationTiming=new JArray();
        public JObject DiagnosticsForVerification=>new JObject{["observation_timing"]=observationTiming.DeepClone(),["submitted_frames"]=submittedFrames,["qualified_frames"]=qualifiedFrames,["in_flight"]=uploadPacer.InFlight,["upload_not_before"]=uploadPacer.NotBefore==double.NegativeInfinity?JValue.CreateNull():new JValue(uploadPacer.NotBefore),["session_generation"]=source,["reacquisition_generation"]=reacquisition,["tracking_generation"]=localTrackingGeneration,["capture_not_before"]=captureNotBefore==double.NegativeInfinity?JValue.CreateNull():new JValue(captureNotBefore),["last_observation"]=lastObservation?.DeepClone()};
#endif
        public void Initialize(RerunXRSession controls,Go2RobotOutlinePresenter presenter)
        {
            Close();if(capture!=null){capture.FrameReady-=SubmitFrame;capture.Unavailable-=CaptureUnavailable;}session=controls;outline=presenter;
            capture=GetComponent<Go2CameraCapture>();if(capture==null)capture=gameObject.AddComponent<Go2CameraCapture>();
            capture.SamplingEnabled=false;capture.FrameReady+=SubmitFrame;capture.Unavailable+=CaptureUnavailable;
        }
        void CaptureUnavailable(string reason){statusCode=reason;if(reason=="Fresh exposure-time tracking is unavailable.")ApplyLocalTracking(false,capture!=null?capture.TrackingGeneration:localTrackingGeneration);RetireCaptures(Time.realtimeSinceStartupAsDouble);retryAt=Time.realtimeSinceStartupAsDouble+5;}
        void Update()
        {
            var demo=session?.Go2Demo;
            if(demo?.Enabled==true&&!demo.DetectorAvailable&&(demo.Ready||!string.IsNullOrEmpty(demo.DetectorReason)))statusCode="Go2 detector restarting";
            else if(statusCode=="Go2 detector restarting"&&demo?.DetectorAvailable==true)statusCode="Reacquiring stationary Go2";
            PollLocalTracking();
            // Hidden workspaces still need robot detection. Only control readiness/motion and app lifecycle gate sampling.
            bool eligible=RefreshCaptureFence();
            if(capture!=null)capture.SamplingEnabled=eligible&&uploadPacer.CanSubmit(Time.realtimeSinceStartupAsDouble);
            if(paused||!focused)return;
            if(demo==null||!demo.Enabled||session.Target==null||string.IsNullOrEmpty(demo.CameraTicket))
            {if(socket!=null||connecting||capture?.IsPlaying==true)Close();return;}
            if(ticket!=demo.CameraTicket||source!=demo.SourceGeneration)
            {Close();ticket=demo.CameraTicket;source=demo.SourceGeneration;retryAt=0;}
            if(reacquisition!=demo.ReacquisitionGeneration){reacquisition=demo.ReacquisitionGeneration;pending=null;outline?.Invalidate();}
            if(capture!=null)outline?.SetTrackingGeneration(localTrackingGeneration);
            if(socket?.State!=WebSocketState.Open&&!connecting&&Time.realtimeSinceStartupAsDouble>=retryAt)Open();
            bool requestHardware=true;
#if UNITY_EDITOR
            requestHardware=!FixtureFramesForVerification;
#endif
            if(requestHardware&&socket?.State==WebSocketState.Open&&capture!=null&&!capture.IsPlaying&&Time.realtimeSinceStartupAsDouble>=retryAt){retryAt=Time.realtimeSinceStartupAsDouble+5;capture.Begin();}
            if(uploadPacer.InFlight&&Time.realtimeSinceStartupAsDouble-sentAt>2){statusCode="Robot camera timed out";Close();retryAt=Time.realtimeSinceStartupAsDouble+3;}
        }
        async void Open()
        {
            RetireCaptures(Time.realtimeSinceStartupAsDouble);connecting=true;int generation=++connectionGeneration;
            lifetime=new CancellationTokenSource();var token=lifetime.Token;
            try
            {
                var credentials=session.Target;
                if(credentials==null||session.Go2Demo.CameraPath!="/go2-camera")throw new InvalidDataException("Camera endpoint differs from connected host");
                var connected=new ClientWebSocket();
                using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token)){
                    deadline.CancelAfter(TimeSpan.FromSeconds(10));
                    try{using(deadline.Token.Register(()=>connected.Dispose()))await connected.ConnectAsync(new UriBuilder("ws",credentials.Endpoint.IdnHost,credentials.Endpoint.Port,"/go2-camera").Uri,deadline.Token);}
                    catch{connected.Dispose();throw;}
                }
                if(generation!=connectionGeneration){connected.Dispose();return;}socket=connected;
                var hello=Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new{type="go2_camera_hello",ticket}));
                await socket.SendAsync(new ArraySegment<byte>(hello),WebSocketMessageType.Text,true,token);
                connecting=false;statusCode="Finding stationary Go2";
                await Receive(generation,connected,token);
            }
            catch(Exception error){if(generation==connectionGeneration&&!token.IsCancellationRequested){statusCode=error.Message;Close();retryAt=Time.realtimeSinceStartupAsDouble+3;}}
            finally{if(generation==connectionGeneration)connecting=false;}
        }
        public async void SubmitFrame(Go2CameraFrame frame)
        {
            bool eligible=RefreshCaptureFence();
            if(frame==null||!eligible||!uploadPacer.CanSubmit(Time.realtimeSinceStartupAsDouble)||socket?.State!=WebSocketState.Open)return;
            if(frame.TrackingGeneration!=localTrackingGeneration||!ExposureIsCurrent(frame.CapturedAt,captureNotBefore,Time.realtimeSinceStartupAsDouble))return;
            var matrix=new float[16];for(int y=0;y<4;y++)for(int x=0;x<4;x++)matrix[y*4+x]=frame.RoomFromOptical[y,x];
            var metadata=new{capture_id=frame.CaptureId,capture_time_ns=frame.CaptureTimeNs,width=frame.Width,height=frame.Height,
                intrinsics=frame.Intrinsics,room_from_optical=matrix,camera_generation=frame.CameraGeneration,
                calibration_generation=frame.CalibrationGeneration,tracking_generation=frame.TrackingGeneration,
                reacquisition_generation=reacquisition,session_generation=source};
            var header=Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(metadata));
            if(header.Length>4096||frame.Gray==null||frame.Gray.Length!=(long)frame.Width*frame.Height||frame.Gray.Length>4*1024*1024){CaptureUnavailable("Invalid calibrated camera frame");return;}
            var bytes=new byte[checked(4+header.Length+frame.Gray.Length)];
            bytes[0]=(byte)header.Length;bytes[1]=(byte)(header.Length>>8);bytes[2]=(byte)(header.Length>>16);bytes[3]=(byte)(header.Length>>24);
            Buffer.BlockCopy(header,0,bytes,4,header.Length);Buffer.BlockCopy(frame.Gray,0,bytes,4+header.Length,frame.Gray.Length);
            if(!uploadPacer.TryBegin(Time.realtimeSinceStartupAsDouble))return;
            pending=frame;sentAt=Time.realtimeSinceStartupAsDouble;int generation=connectionGeneration;
            #if UNITY_EDITOR
            submittedFrames++;
#endif
            try{await socket.SendAsync(new ArraySegment<byte>(bytes),WebSocketMessageType.Binary,true,lifetime.Token);}
            catch(Exception error){if(generation==connectionGeneration){CaptureUnavailable(error.Message);Close();}}
        }
        async Task Receive(int generation,WebSocket connected,CancellationToken token)
        {
            var buffer=new byte[4096];
            while(!token.IsCancellationRequested&&generation==connectionGeneration)
            {
                using(var message=new MemoryStream())
                {
                    WebSocketReceiveResult result;
                    do
                    {
                        result=await connected.ReceiveAsync(new ArraySegment<byte>(buffer),token);
                        if(result.MessageType!=WebSocketMessageType.Text||message.Length+result.Count>8192)throw new InvalidDataException("Invalid camera result frame");
                        message.Write(buffer,0,result.Count);
                    }while(!result.EndOfMessage);
                    var value=JObject.Parse(Encoding.UTF8.GetString(message.ToArray()));
                    if(generation!=connectionGeneration)return;
                    if((string)value["type"]=="go2_camera_ready")continue;
#if UNITY_EDITOR
                    lastObservation=(JObject)value.DeepClone();
                    if(observationTiming.Count>=128)observationTiming.RemoveAt(0);
                    observationTiming.Add(new JObject{["capture_id"]=pending?.CaptureId,["captured_at"]=pending?.CapturedAt,["received_at"]=Time.realtimeSinceStartupAsDouble,["qualified"]=value["qualified"]?.DeepClone(),["reason"]=value["reason"]?.DeepClone()});
#endif
                    bool eligible=RefreshCaptureFence();
                    var frame=pending;pending=null;uploadPacer.ObserveReply(Time.realtimeSinceStartupAsDouble);
                    if((string)value["type"]!="go2_observation"||frame==null){outline?.Invalidate();statusCode=(string)value["reason"]??"Camera observation unavailable";continue;}
                    bool correlated=(ulong?)value["capture_id"]==frame.CaptureId&&(long?)value["capture_time_ns"]==frame.CaptureTimeNs
                        &&(ulong?)value["camera_generation"]==frame.CameraGeneration&&(ulong?)value["calibration_generation"]==frame.CalibrationGeneration
                        &&(ulong?)value["tracking_generation"]==frame.TrackingGeneration&&(ulong?)value["session_generation"]==source
                        &&(ulong?)value["source_generation"]==source&&(ulong?)value["reacquisition_generation"]==reacquisition;
                    if(!eligible||!correlated||capture==null||frame.TrackingGeneration!=localTrackingGeneration||!ExposureIsCurrent(frame.CapturedAt,captureNotBefore,Time.realtimeSinceStartupAsDouble)
                        ||session.Go2Demo.SourceGeneration!=source||session.Go2Demo.ReacquisitionGeneration!=reacquisition||!session.Go2Demo.OutlineEligible||(bool?)value["outline_eligible"]!=true||(bool?)value["qualified"]!=true)
                    {outline?.Invalidate();statusCode=(string)value["reason"]??"Reacquiring stationary Go2";continue;}
                    var pose=value["room_from_base"] as JArray;if(pose==null||pose.Count!=16)throw new InvalidDataException("Invalid robot pose");
                    var matrix=new Matrix4x4();for(int y=0;y<4;y++)for(int x=0;x<4;x++)matrix[y,x]=(float)pose[y*4+x];
                    outline.SetTrackingGeneration(frame.TrackingGeneration);
                    outline.ApplyObservation(matrix,frame.CapturedAt,source,frame.TrackingGeneration);statusCode="Stationary Go2 found";
#if UNITY_EDITOR
                    qualifiedFrames++;
#endif
                }
            }
        }
        void PollLocalTracking()
        {
            if(session?.Go2Demo.Enabled!=true)return;
            bool valid=false;ulong generation=localTrackingGeneration;
            if(!paused&&focused)
            {
#if UNITY_EDITOR
                if(FixtureFramesForVerification){valid=true;generation=capture!=null?capture.TrackingGeneration:0;}
                else
#endif
                {
                    if(trackingFeature==null&&OpenXRSettings.Instance!=null)trackingFeature=OpenXRSettings.Instance.GetFeature<CameraCaptureFeature>();
                    if(trackingFeature!=null&&trackingFeature.enabled)valid=ProbeHeadTracking(trackingFeature,out generation);
                }
            }
            ApplyLocalTracking(valid,generation);
        }
        /// <summary>Validity only: uses no camera permission, capture session, image acquisition or pixel copying.</summary>
        public static bool ProbeHeadTracking(CameraCaptureFeature feature,out ulong generation)
        {
            generation=0;return feature!=null&&feature.TryPollTracking(out generation);
        }
        void ApplyLocalTracking(bool valid,ulong generation)
        {
            bool changed=localTrackingValid!=valid||localTrackingGeneration!=generation;
            localTrackingValid=valid;localTrackingGeneration=generation;
            if(changed){RetireCaptures(Time.realtimeSinceStartupAsDouble);outline?.SetTrackingGeneration(generation);}
            if(!valid&&session?.Go2Demo.Enabled==true)statusCode="Fresh exposure-time tracking is unavailable.";
            else if(valid&&statusCode=="Fresh exposure-time tracking is unavailable.")statusCode="Reacquiring stationary Go2";
            var demo=session?.Go2Demo;if(demo!=null&&demo.LocalTrackingValid!=valid)RetireOwnedTrackingIntent(demo,valid);
        }
        async void RetireOwnedTrackingIntent(Go2DemoSession demo,bool valid)
        {
            // The managed owner retires its flag/intents synchronously, then sends at most
            // one bounded owner-context cancel/Stop. A passive observer sends no Stop.
            using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            {
                try{await demo.SetLocalTrackingValidAsync(valid,deadline.Token);}
                catch(OperationCanceledException){}
                catch(Exception error){Debug.LogWarning("Go2 tracking intent retirement: "+error.Message);}
            }
        }
        bool RefreshCaptureFence()
        {
            var demo=session?.Go2Demo;ulong tracking=localTrackingGeneration;
            bool eligible=!paused&&focused&&localTrackingValid&&demo?.Ready==true&&demo.LocalTrackingValid&&demo.OutlineEligible&&!demo.MotionUncertain
                &&demo.Phase!=Go2CandidatePhase.Submitting&&demo.Phase!=Go2CandidatePhase.Executing;
            ulong currentSource=demo?.SourceGeneration??0,currentReacquisition=demo?.ReacquisitionGeneration??0;
            if(fenceOwner!=session||fenceSource!=currentSource||fenceReacquisition!=currentReacquisition||fenceTracking!=tracking||fenceEligible!=eligible)
            {
                RetireCaptures(Time.realtimeSinceStartupAsDouble);
                fenceOwner=session;fenceSource=currentSource;fenceReacquisition=currentReacquisition;fenceTracking=tracking;fenceEligible=eligible;
            }
            return eligible;
        }
        void RetireCaptures(double boundary)
        {
            captureNotBefore=Math.Max(captureNotBefore,boundary);pending=null;outline?.Invalidate();
        }
        /// <summary>Exposure time, not callback time or newly attached generation labels, establishes freshness.</summary>
        public static bool ExposureIsCurrent(double capturedAt,double notBefore,double now)
            =>!double.IsNaN(capturedAt)&&!double.IsInfinity(capturedAt)&&!double.IsNaN(now)&&!double.IsInfinity(now)
                &&capturedAt>notBefore&&capturedAt<=now+.01&&now-capturedAt<=.5;
        void Close()
        {
            RetireCaptures(Time.realtimeSinceStartupAsDouble);fenceOwner=null;fenceEligible=false;
            connectionGeneration++;connecting=false;uploadPacer.Reset();pending=null;
            lifetime?.Cancel();socket?.Dispose();socket=null;lifetime?.Dispose();lifetime=null;
            if(capture!=null){capture.SamplingEnabled=false;capture.End();}outline?.Invalidate();
        }
        void OnApplicationPause(bool pause){paused=pause;if(pause){ApplyLocalTracking(false,localTrackingGeneration);Close();}}
        void OnApplicationFocus(bool focus){focused=focus;if(!focus){ApplyLocalTracking(false,localTrackingGeneration);Close();}}
        void OnDisable(){ApplyLocalTracking(false,localTrackingGeneration);Close();}
        void OnDestroy(){Close();if(capture!=null){capture.FrameReady-=SubmitFrame;capture.Unavailable-=CaptureUnavailable;}}
    }
}
