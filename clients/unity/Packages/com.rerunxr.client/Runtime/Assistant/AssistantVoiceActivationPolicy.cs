namespace RerunXR.Client.Assistant
{
    public enum AssistantVoiceActivation { StartCapture, FinishCapture, AwaitResult, CancelPermission }
    /// <summary>A stop tap remains a stop when automatic endpointing wins the race.</summary>
    public static class AssistantVoiceActivationPolicy
    {
        public static AssistantVoiceActivation Resolve(bool permissionPending,bool listening,bool transcribing,bool modelPending,bool responsePreparing)
        {
            if(permissionPending)return AssistantVoiceActivation.CancelPermission;
            if(transcribing||modelPending||responsePreparing)return AssistantVoiceActivation.AwaitResult;
            return listening?AssistantVoiceActivation.FinishCapture:AssistantVoiceActivation.StartCapture;
        }
    }
}
