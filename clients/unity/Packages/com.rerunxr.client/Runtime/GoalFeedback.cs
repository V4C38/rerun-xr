#nullable enable
using System;
using System.IO;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client
{
    public sealed class GoalFeedbackConfiguration
    {
        public string StoreId { get; }
        public string Timeline { get; }
        public string SpaceOrigin { get; }
        public string PosePath { get; }
        public string PlannerFrame { get; }
        public double DistanceMetres { get; }
        public double HoldSeconds { get; }
        public double MaxPoseAgeSeconds { get; }
        public double SecondsPerTick { get; }
        readonly double[] plannerFromOrigin, plannerFromRoot;
        public GoalFeedbackConfiguration(string store, string timeline, string origin, string path, string frame,
            double[] plannerFromOrigin, double distance, double hold, double age, double secondsPerTick, double[] plannerFromRoot)
        {
            StoreId = Text(store, false); Timeline = Text(timeline, false); SpaceOrigin = Text(origin, true);
            PosePath = Text(path, true); PlannerFrame = Text(frame, false);
            if (plannerFromOrigin == null || plannerFromOrigin.Length != 16) throw new InvalidDataException("Navigation calibration needs 16 values");
            foreach (var value in plannerFromOrigin) if (!Finite(value)) throw new InvalidDataException("Nonfinite navigation calibration");
            if (plannerFromOrigin[12] != 0 || plannerFromOrigin[13] != 0 || plannerFromOrigin[14] != 0 || plannerFromOrigin[15] != 1) throw new InvalidDataException("Navigation calibration must be affine");
            var m = plannerFromOrigin;
            var det = m[0]*(m[5]*m[10]-m[6]*m[9])-m[1]*(m[4]*m[10]-m[6]*m[8])+m[2]*(m[4]*m[9]-m[5]*m[8]);
            if (!Finite(det) || det == 0) throw new InvalidDataException("Singular navigation calibration");
            if (!Finite(distance) || distance < .01 || distance > 1 || !Finite(hold) || hold < .2 || hold > 10 || !Finite(age) || age < .1 || age > 5 || !Finite(secondsPerTick) || secondsPerTick <= 0 || secondsPerTick > 1)
                throw new InvalidDataException("Explicit bounded goal feedback tolerances required");
            if(plannerFromRoot==null||plannerFromRoot.Length!=16)throw new InvalidDataException("Explicit planner-from-root calibration needs 16 values");
            foreach(var v in plannerFromRoot)if(!Finite(v))throw new InvalidDataException("Nonfinite planner-from-root calibration");
            var root=plannerFromRoot;
            var rootDet=root[0]*(root[5]*root[10]-root[6]*root[9])-root[1]*(root[4]*root[10]-root[6]*root[8])+root[2]*(root[4]*root[9]-root[5]*root[8]);
            if(root[12]!=0||root[13]!=0||root[14]!=0||root[15]!=1||!Finite(rootDet)||rootDet==0)throw new InvalidDataException("Invalid planner-from-root calibration");
            this.plannerFromRoot=(double[])root.Clone();
            this.plannerFromOrigin = (double[])m.Clone(); DistanceMetres = distance; HoldSeconds = hold; MaxPoseAgeSeconds = age; SecondsPerTick = secondsPerTick;
        }
        static string Text(string value, bool path) { if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || (path && value[0] != '/')) throw new InvalidDataException("Invalid goal feedback source identity"); return value; }
        internal static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        public bool Matches(GoalFeedbackConfiguration? other)
        {
            if(other==null||StoreId!=other.StoreId||Timeline!=other.Timeline||SpaceOrigin!=other.SpaceOrigin||PosePath!=other.PosePath||PlannerFrame!=other.PlannerFrame||DistanceMetres!=other.DistanceMetres||HoldSeconds!=other.HoldSeconds||MaxPoseAgeSeconds!=other.MaxPoseAgeSeconds||SecondsPerTick!=other.SecondsPerTick)return false;
            for(var i=0;i<16;i++)if(plannerFromOrigin[i]!=other.plannerFromOrigin[i]||plannerFromRoot[i]!=other.plannerFromRoot[i])return false;
            return true;
        }
        public double[] GoalInPlanner(double[] position)
        {
            if (position == null || position.Length != 3) throw new InvalidDataException("Goal needs three coordinates");
            var result = new double[3];
            for (var row = 0; row < 3; row++) { result[row] = plannerFromOrigin[row*4+3]; for (var column = 0; column < 3; column++) result[row] += plannerFromOrigin[row*4+column]*position[column]; if (!Finite(result[row])) throw new InvalidDataException("Goal calibration overflow"); }
            return result;
        }
        static double Number(JToken? value)
        {
            if(value==null||(value.Type!=JTokenType.Integer&&value.Type!=JTokenType.Float))throw new InvalidDataException("Goal feedback numeric field must be numeric");
            return value.Value<double>();
        }
        static string String(JToken? value)
        {
            if(value?.Type!=JTokenType.String)throw new InvalidDataException("Goal feedback source field must be a string");
            return value.Value<string>()!;
        }
        public static GoalFeedbackConfiguration Read(JObject value)
        {
            var matrix = value["planner_from_origin"] as JArray ?? throw new InvalidDataException("Missing navigation calibration");
            if(matrix.Count!=16)throw new InvalidDataException("Navigation calibration needs exactly 16 values");
            var m = new double[16]; for (var i=0;i<m.Length;i++) m[i]=Number(matrix[i]);
            var root=value["planner_from_root"] as JArray??throw new InvalidDataException("Missing planner-from-root calibration");
            if(root.Count!=16)throw new InvalidDataException("Planner-from-root calibration needs exactly 16 values");
            var r=new double[16];for(var i=0;i<16;i++)r[i]=Number(root[i]);
            return new GoalFeedbackConfiguration(String(value["store_id"]), String(value["timeline"]), String(value["space_origin"]), String(value["pose_path"]), String(value["frame_id"]), m,
                Number(value["distance_metres"]), Number(value["hold_seconds"]), Number(value["max_pose_age_seconds"]), Number(value["seconds_per_tick"]),r);
        }
    }
    public enum GoalFeedbackPhase { None, AwaitingDelivery, DeliveryFailed, Unverified, AwaitingPose, OutsideTolerance, Holding, Reached }
    /// <summary>Recorded pose observation only. Neither transport ACK nor this model establishes physical robot arrival.</summary>
    public sealed class GoalFeedback
    {
        GoalFeedbackConfiguration? config; double[]? goal; long goalCursor, lastSourceTime, lastCursor; double lastReceived, insideWall, lastX, lastY, lastZ; long insideSource; bool haveSample, inside, delivered;
        public GoalFeedbackPhase Phase { get; private set; }
        public int AcceptedObservations { get; private set; }
        public long? LastSourceTime => haveSample ? lastSourceTime : (long?)null;
        public bool MarkerVisible => Phase != GoalFeedbackPhase.None && Phase != GoalFeedbackPhase.Reached;
        public double? DistanceMetres { get; private set; }
        public string Status { get; private set; } = "No navigation goal";
        public string StoreId { get; private set; } = "";
        public string Timeline { get; private set; } = "";
        public bool ConfigurationMatches(GoalFeedbackConfiguration? value) => config==null ? value==null : config.Matches(value);
        public void Begin(GoalFeedbackConfiguration? configuration, string store, string timeline, string origin, long cursor, double[] position, double now)
        {
            Clear(); StoreId=store; Timeline=timeline; goalCursor=cursor; lastReceived=now;
            if (configuration != null && configuration.StoreId==store && configuration.Timeline==timeline && configuration.SpaceOrigin==origin) {config=configuration;goal=config.GoalInPlanner(position);}
            Phase=GoalFeedbackPhase.AwaitingDelivery; Status="Goal delivery pending · arrival unverified";
        }
        public void Delivery(bool success)
        {
            if (Phase==GoalFeedbackPhase.None) return;
            delivered=success; inside=false; haveSample=false;
            Phase=success ? config==null ? GoalFeedbackPhase.Unverified : GoalFeedbackPhase.AwaitingPose : GoalFeedbackPhase.DeliveryFailed;
            Status=success ? config==null ? "Goal delivered · pose feedback not configured · arrival unverified" : "Goal delivered · waiting for fresh recorded pose" : "Goal delivery failed · arrival unverified";
        }
        public void InvalidateObservation(string reason) { if (!delivered || Phase==GoalFeedbackPhase.Reached || Phase==GoalFeedbackPhase.None) return; inside=false; haveSample=false; Phase=config==null?GoalFeedbackPhase.Unverified:GoalFeedbackPhase.AwaitingPose; DistanceMetres=null;Status=reason; }
        public bool Observe(string store, string timeline, string posePath, string frame, long cursor, long? sourceTime, double[] plannerPosition, double now)
        {
            if (!delivered || config==null || goal==null || Phase==GoalFeedbackPhase.Reached || store!=StoreId || timeline!=Timeline || posePath!=config.PosePath || frame!=config.PlannerFrame) return false;
            if (!sourceTime.HasValue || plannerPosition==null || plannerPosition.Length!=3 || !GoalFeedbackConfiguration.Finite(now)) { InvalidateObservation("Recorded pose unavailable · arrival unverified"); return false; }
            foreach (var coordinate in plannerPosition) if (!GoalFeedbackConfiguration.Finite(coordinate)) { InvalidateObservation("Recorded pose invalid · arrival unverified"); return false; }
            var sample=sourceTime.Value;
            var age=((decimal)cursor-sample)*(decimal)config.SecondsPerTick;
            // Reject invalid cursor/source age before considering a duplicate a harmless no-op.
            if(sample<=goalCursor || age<0 || age>(decimal)config.MaxPoseAgeSeconds ||
                (haveSample && (cursor<lastCursor || sample<lastSourceTime || now<lastReceived))) {
                InvalidateObservation("Recorded pose stale or reversed · arrival unverified"); return false;
            }
            if(haveSample && sample==lastSourceTime) {
                if(plannerPosition[0]!=lastX||plannerPosition[1]!=lastY||plannerPosition[2]!=lastZ) {
                    InvalidateObservation("Recorded pose changed without advancing oldest source time · hold restarted"); return false;
                }
                lastCursor=cursor; Tick(now); return false;
            }
            // A callback may resume before the next frame's Tick after a stall.
            // Fresh endpoints must not bridge an unobserved wall/source gap.
            if(haveSample && (now-lastReceived>config.MaxPoseAgeSeconds ||
                ((decimal)sample-lastSourceTime)*(decimal)config.SecondsPerTick>(decimal)config.MaxPoseAgeSeconds))
                InvalidateObservation("Recorded pose observation gap · hold restarted");
            lastCursor=cursor;
            lastSourceTime=sample; lastReceived=now; haveSample=true; if(AcceptedObservations<int.MaxValue)AcceptedObservations++;
            lastX=plannerPosition[0];lastY=plannerPosition[1];lastZ=plannerPosition[2];
            var dx=plannerPosition[0]-goal[0];var dy=plannerPosition[1]-goal[1];var dz=plannerPosition[2]-goal[2];
            var distance=Math.Sqrt(dx*dx+dy*dy+dz*dz); DistanceMetres=distance;
            if (!GoalFeedbackConfiguration.Finite(distance) || distance>config.DistanceMetres) {inside=false;Phase=GoalFeedbackPhase.OutsideTolerance;Status="Recorded pose outside goal tolerance";return true;}
            if (!inside) {inside=true;insideWall=now;insideSource=sample;}
            var sourceHeld=((decimal)sample-insideSource)*(decimal)config.SecondsPerTick;
            if (now-insideWall>=config.HoldSeconds && sourceHeld>=(decimal)config.HoldSeconds) {Phase=GoalFeedbackPhase.Reached;Status="Recorded pose reached goal tolerance · physical arrival unverified";}
            else {Phase=GoalFeedbackPhase.Holding;Status="Recorded pose within tolerance · observing configured hold";}
            return true;
        }
        public void Tick(double now) { if (haveSample && config!=null && now-lastReceived>config.MaxPoseAgeSeconds) InvalidateObservation("Recorded pose updates stopped · arrival unverified"); }
        public void Clear() {AcceptedObservations=0;config=null;goal=null;inside=false;haveSample=false;delivered=false;DistanceMetres=null;Phase=GoalFeedbackPhase.None;Status="No navigation goal";StoreId="";Timeline="";}
    }
}
