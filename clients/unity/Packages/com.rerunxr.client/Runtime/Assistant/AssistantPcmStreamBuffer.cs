#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace RerunXR.Client.Assistant
{
    /// <summary>Bounded PCM producer queue; Unity consumes copied sample blocks on its own thread.</summary>
    public sealed class AssistantPcmStreamBuffer
    {
        readonly object sync=new object();readonly Queue<float[]> ready=new Queue<float[]>();
        float[] pending=new float[4096];int pendingCount,lowByte=-1,frames;bool canceled;
        public int Frames{get{lock(sync)return frames;}}
        public AssistantSpeechPcmReceipt? Receipt{get;private set;}
        public bool HasAudibleSamples{get;private set;}
        public void Append(byte[] bytes,int count)
        {
            lock(sync){if(canceled)throw new OperationCanceledException();if(Receipt!=null||count<0||count>bytes.Length)throw new InvalidDataException("Invalid PCM stream state");
                for(int i=0;i<count;i++){
                    if(lowByte<0){lowByte=bytes[i];continue;}
                    if(++frames>OpenAiSpeechClient.MaximumPcmFrames)throw new InvalidDataException("Speech PCM exceeds its bounds");
                    short sample=(short)(lowByte|(bytes[i]<<8));lowByte=-1;float value=sample/32768f;if(Math.Abs(value)>.001f)HasAudibleSamples=true;pending[pendingCount++]=value;
                    if(pendingCount==pending.Length){ready.Enqueue(pending);pending=new float[4096];pendingCount=0;}
                }
            }
        }
        public void Complete(AssistantSpeechPcmReceipt receipt)
        {
            lock(sync){if(canceled)throw new OperationCanceledException();if(Receipt!=null||lowByte>=0||frames==0||receipt.Frames!=frames||!HasAudibleSamples)throw new InvalidDataException("Speech PCM is incomplete or silent");
                if(pendingCount>0){var tail=new float[pendingCount];Array.Copy(pending,tail,pendingCount);ready.Enqueue(tail);pendingCount=0;}Receipt=receipt;
            }
        }
        public bool TryRead(out float[]? block){lock(sync){block=ready.Count==0?null:ready.Dequeue();return block!=null;}}
        public AssistantSpeechPcmReceipt? CompletedReceipt(){lock(sync)return Receipt;}
        public bool Audible(){lock(sync)return HasAudibleSamples;}
        public void Cancel(){lock(sync){canceled=true;ready.Clear();pendingCount=0;}}
    }
}
