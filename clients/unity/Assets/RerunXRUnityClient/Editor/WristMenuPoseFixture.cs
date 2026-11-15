#if UNITY_EDITOR
using System;
using System.Reflection;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Supplies a tracked pose to the actual wrist surface in host-only scenarios.</summary>
    public sealed class WristMenuPoseFixture:IDisposable
    {
        const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        readonly AppNavigationPanel navigation;readonly object surface;readonly Type type;
        readonly double admitted=Time.realtimeSinceStartupAsDouble;
        public WristMenuPoseFixture(AppNavigationPanel owner){
            navigation=owner;surface=typeof(AppNavigationPanel).GetField("left",Fields).GetValue(owner);type=surface.GetType();
            navigation.VerificationOwnsWristPose=true;
        }
        public bool Ready=>Time.realtimeSinceStartupAsDouble-admitted>=ButtonActivationGuard.DelaySeconds+.1;
        public bool Present(Camera camera){
            var position=camera.transform.TransformPoint(new Vector3(-.12f,-.09f,.42f));var rotation=camera.transform.rotation;
            type.GetField("Position",Fields).SetValue(surface,position);type.GetField("Rotation",Fields).SetValue(surface,rotation);type.GetField("Visible",Fields).SetValue(surface,true);
            var root=(Transform)type.GetField("Root",Fields).GetValue(surface);var reveal=(PanelReveal)type.GetField("Reveal",Fields).GetValue(surface);
            reveal.SetVisible(true);root.SetPositionAndRotation(position,rotation);root.localScale=Vector3.one*(.024f/90);
            reveal.Apply(90,Time.unscaledDeltaTime);root.SetPositionAndRotation(position,rotation);root.localScale=Vector3.one*(.024f/90*PanelReveal.Ease(reveal.Progress));root.GetComponent<Canvas>().enabled=true;
            return reveal.Interactive&&Ready;
        }
        public void Dispose(){
            if(navigation==null)return;navigation.Release();navigation.VerificationOwnsWristPose=false;
            type.GetField("Visible",Fields).SetValue(surface,false);((PanelReveal)type.GetField("Reveal",Fields).GetValue(surface)).HideImmediately();
            ((Transform)type.GetField("Root",Fields).GetValue(surface)).GetComponent<Canvas>().enabled=false;
        }
    }
}
#endif
