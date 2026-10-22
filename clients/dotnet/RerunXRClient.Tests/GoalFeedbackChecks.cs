using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
public static class GoalFeedbackChecks
{
    static void Check(bool value,string message){if(!value)throw new Exception(message);}
    static readonly double[] Identity={1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1};
    static GoalFeedbackConfiguration Config()=>new GoalFeedbackConfiguration("Recording:exact","robot_time","/map","/robot/base","planner",Identity,.1,.5,1,1e-9,Identity);
    static void Begin(GoalFeedback f){f.Begin(Config(),"Recording:exact","robot_time","/map",1000000000,new double[]{2,3,4},0);}
    static bool At(GoalFeedback f,long time,double wall,double x=2)=>f.Observe("Recording:exact","robot_time","/robot/base","planner",time,time,new double[]{x,3,4},wall);
    public static async Task Run()
    {
        var f=new GoalFeedback();Begin(f);
        Check(!At(f,1100000000,.1)&&f.Phase==GoalFeedbackPhase.AwaitingDelivery,"Pose cannot imply command delivery");
        f.Delivery(true);Check(f.Phase==GoalFeedbackPhase.AwaitingPose&&f.MarkerVisible,"ACK must retain ring, not arrive");
        At(f,1100000000,.1);Check(f.Phase==GoalFeedbackPhase.Holding,"First observed pose requires hold");
        At(f,1800000000,.2);Check(f.Phase==GoalFeedbackPhase.Holding,"Fast seek cannot replace wall hold");
        At(f,1900000000,.7);Check(f.Phase==GoalFeedbackPhase.Reached&&!f.MarkerVisible,"Distinct fresh source samples and wall dwell reach tolerance");
        Check(f.Status.Contains("physical arrival unverified"),"Recorded feedback cannot claim robot execution");
        Begin(f);f.Delivery(true);At(f,1100000000,.1);At(f,1200000000,.8);Check(f.Phase!=GoalFeedbackPhase.Reached,"Wall dwell alone cannot replace source dwell");
        At(f,1300000000,.9,5);Check(f.Phase==GoalFeedbackPhase.OutsideTolerance,"Leaving sphere resets dwell");
        At(f,1400000000,1);At(f,2000000000,1.7);Check(f.Phase==GoalFeedbackPhase.Reached,"Reenter starts independent dwell");
        Begin(f);f.Delivery(true);At(f,1100000000,.1);At(f,1100000000,2);Check(f.Phase==GoalFeedbackPhase.AwaitingPose,"Duplicate pose cannot refresh wall freshness");
        Begin(f);f.Delivery(true);At(f,1100000000,.1);
        Check(!f.Observe("Recording:exact","robot_time","/robot/base","planner",1050000000,1100000000,new double[]{2,3,4},.3)&&f.Phase==GoalFeedbackPhase.AwaitingPose,"Duplicate sample at reversed cursor must reset dwell before duplicate handling");
        At(f,1600000000,.7);Check(f.Phase==GoalFeedbackPhase.Holding,"Forward sample after reversed duplicate starts fresh hold");
        At(f,1700000000,1.3);Check(f.Phase!=GoalFeedbackPhase.Reached,"Earlier hold cannot survive reversed duplicate");
        Begin(f);f.Delivery(true);At(f,1100000000,.1);
        Check(!f.Observe("Recording:exact","robot_time","/robot/base","planner",3000000000,1100000000,new double[]{2,3,4},.3)&&f.Phase==GoalFeedbackPhase.AwaitingPose,"Duplicate with stale source age must reset dwell");
        Begin(f);f.Delivery(true);At(f,1100000000,.1);At(f,1300000000,1.5);
        Check(f.Phase==GoalFeedbackPhase.Holding,"Fresh callback after wall stall restarts hold even before Tick");
        At(f,1900000000,1.9);Check(f.Phase!=GoalFeedbackPhase.Reached,"Unobserved wall gap cannot count toward dwell");
        Begin(f);f.Delivery(true);At(f,1100000000,.1);At(f,2300000000,.7);
        Check(f.Phase==GoalFeedbackPhase.Holding,"Large source jump restarts hold despite fresh current row");
        At(f,2400000000,1.3);Check(f.Phase!=GoalFeedbackPhase.Reached,"Unobserved source gap cannot count toward dwell");
        Begin(f);f.Delivery(true);At(f,1100000000,.1);At(f,1100000000,.2,5);
        Check(f.Phase==GoalFeedbackPhase.AwaitingPose,"Changed pose with unchanged oldest edge timestamp cannot be ignored as a duplicate");
        At(f,1700000000,.8);Check(f.Phase==GoalFeedbackPhase.Holding,"Returning after same-time outside pose starts a new hold");
        At(f,1800000000,1.4);Check(f.Phase!=GoalFeedbackPhase.Reached,"Old inside dwell cannot survive a same-time changed pose");
        Begin(f);f.Delivery(true);Check(!f.Observe("other","robot_time","/robot/base","planner",1500000000,1500000000,new double[]{2,3,4},.5),"Exact original store required");
        Check(!f.Observe("Recording:exact","other","/robot/base","planner",1500000000,1500000000,new double[]{2,3,4},.5),"Exact timeline required");
        Check(!f.Observe("Recording:exact","robot_time","/another","planner",1500000000,1500000000,new double[]{2,3,4},.5),"Configured pose path required");
        Check(!f.Observe("Recording:exact","robot_time","/robot/base","wrong",1500000000,1500000000,new double[]{2,3,4},.5),"Planner calibration frame required");
        Check(!f.Observe("Recording:exact","robot_time","/robot/base","planner",3000000000,1100000000,new double[]{2,3,4},.5),"Stale source pose cannot imply arrival");
        Check(!f.Observe("Recording:exact","robot_time","/robot/base","planner",1500000000,null,new double[]{2,3,4},.5),"Static pose cannot establish navigation progress");
        Check(!At(f,900000000,.5),"Pre-command or reverse pose cannot arrive");
        f.Clear();Check(!f.MarkerVisible&&f.Phase==GoalFeedbackPhase.None,"Source/visibility/seek cancellation clears goal");
        f.Begin(null,"s","t","/",0,new double[]{0,0,0},0);f.Delivery(true);Check(f.Phase==GoalFeedbackPhase.Unverified&&f.MarkerVisible,"Unconfigured source remains explicitly unverified");
        Begin(f);f.Delivery(false);Check(f.Phase==GoalFeedbackPhase.DeliveryFailed&&!At(f,1500000000,1),"Delivery failure never arms observation");
        var calibrated=new GoalFeedbackConfiguration("s","t","/","/robot","m",new double[]{0,-.001,0,10,.001,0,0,20,0,0,.001,30,0,0,0,1},.1,.5,1,1e-9,Identity);
        var mapped=calibrated.GoalInPlanner(new double[]{1000,2000,3000});Check(mapped[0]==8&&mapped[1]==21&&mapped[2]==33,"Exact goal origin basis/units calibration");
        JObject? sent=null;using var commands=new WritebackCommands((message,_)=>{sent=JObject.FromObject(message);return Task.CompletedTask;});
        commands.Configure(new JObject{{"available",true},{"configured",true},{"kinds",new JArray("click")},{"goal_feedback",new JObject{{"store_id","Recording:exact"},{"timeline","robot_time"},{"space_origin","/map"},{"pose_path","/robot/base"},{"frame_id","planner"},{"planner_from_origin",new JArray(Identity)},{"planner_from_root",new JArray(Identity)},{"distance_metres",.1},{"hold_seconds",.5},{"max_pose_age_seconds",1},{"seconds_per_tick",1e-9}}}});
        var task=commands.ObservePoseAsync(CancellationToken.None);Check(sent?["type"]?.Value<string>()=="navigation_pose_request","Actual control request");
        var id=sent!["request_id"]!.Value<ulong>();commands.ReceivePose(new JObject{{"request_id",id+1},{"ok",true}});Check(!task.IsCompleted,"Unrelated reply cannot finish observation");
        commands.SourceChanged();try{await task;throw new Exception("Source switch failed to cancel observation");}catch(InvalidOperationException){}
        task=commands.ObservePoseAsync(CancellationToken.None);id=sent!["request_id"]!.Value<ulong>();commands.ReceivePose(new JObject{{"request_id",id},{"ok",true},{"source_time",123}});Check((await task)["source_time"]!.Value<int>()==123,"Correlated original pose response");
        Console.WriteLine("GOAL_FEEDBACK_CHECKS_PASS");
    }
}
