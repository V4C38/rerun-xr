package io.rerun.xr.assistant;

import android.app.Service;
import android.util.Log;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.MediaRecorder;
import android.media.audiofx.NoiseSuppressor;
import android.os.Bundle;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.Message;
import android.os.Messenger;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicLong;
import org.json.JSONObject;

/** Private microphone owner only. No provider key, network client, or local speech models. */
public final class LocalSpeechService extends Service {
    private final AtomicLong generation=new AtomicLong(-1),finishRequested=new AtomicLong(-1);
    private final ThreadPoolExecutor worker=new ThreadPoolExecutor(1,1,10,TimeUnit.SECONDS,new ArrayBlockingQueue<>(2));
    private volatile AudioRecord recorder;
    private volatile String configurationId="";
    private volatile Messenger replies;
    private final Messenger receiver=new Messenger(new Handler(Looper.getMainLooper()){
        @Override public void handleMessage(Message message){
            String requestIdentity=message.getData().getString("configuration_id","");long requestGeneration=message.getData().getLong("generation",-1);
            try{
                JSONObject command=new JSONObject(message.getData().getString("json","{}"));String operation=command.getString("op"),identity=command.getString("configuration_id");
                if(!requestIdentity.equals(identity)||command.optLong("generation",-1)!=requestGeneration)throw new IllegalArgumentException("Speech request envelope differs");
                if(operation.equals("configure")){cancel();configurationId=identity;replies=message.replyTo;worker.getQueue().clear();emit(identity,"ready",-1,null);return;}
                if(!identity.equals(configurationId))return;
                if(operation.equals("cancel")){cancel();return;}
                long id=command.getLong("generation");
                if(operation.equals("finish")){if(generation.get()==id&&finishRequested.compareAndSet(-1,id)){
                    Log.i("RerunXRVoice","stage=finish_requested generation="+id);
                    // AudioRecord.read(READ_BLOCKING) must be released even if the device stops producing samples.
                    AudioRecord input=recorder;if(input!=null)try{input.stop();}catch(RuntimeException ignored){}
                }return;}
                if(!operation.equals("listen")||id<0)throw new IllegalArgumentException("Invalid capture operation");
                cancel();generation.set(id);Log.i("RerunXRVoice","stage=listen_requested generation="+id);worker.getQueue().clear();
                worker.execute(()->{try{capture(identity,id);}catch(Exception error){if(current(identity,id))emit(identity,"error",id,"Microphone capture is unavailable");}});
            }catch(Exception error){if(requestIdentity.equals(configurationId))emit(requestIdentity,"decoding_error",requestGeneration,"Invalid microphone request");}
        }
    });
    @Override public IBinder onBind(Intent intent){return receiver.getBinder();}
    @Override public boolean onUnbind(Intent intent){cancel();stopSelf();return false;}
    @Override public void onDestroy(){cancel();worker.getQueue().clear();worker.shutdownNow();super.onDestroy();}
    private boolean current(String identity,long id){return identity.equals(configurationId)&&generation.get()==id;}
    private void cancel(){generation.set(-1);finishRequested.set(-1);AudioRecord value=recorder;if(value!=null)try{value.stop();}catch(RuntimeException ignored){}}
    private void release(AudioRecord input){if(recorder==input)recorder=null;try{input.stop();}catch(RuntimeException ignored){}input.release();}
    private void capture(String identity,long id)throws Exception{
        if(!current(identity,id))return;
        if(finishRequested.get()==id){emit(identity,"input_empty",id,null);return;}
        if(checkSelfPermission("android.permission.RECORD_AUDIO")!=PackageManager.PERMISSION_GRANTED)throw new SecurityException("Microphone permission is required");
        final int rate=16000;int minimum=AudioRecord.getMinBufferSize(rate,AudioFormat.CHANNEL_IN_MONO,AudioFormat.ENCODING_PCM_16BIT);
        if(minimum<=0)throw new IllegalStateException("Microphone format is unavailable");
        AudioRecord input=new AudioRecord(MediaRecorder.AudioSource.VOICE_RECOGNITION,rate,AudioFormat.CHANNEL_IN_MONO,AudioFormat.ENCODING_PCM_16BIT,Math.max(minimum*2,6400));
        if(input.getState()!=AudioRecord.STATE_INITIALIZED){input.release();throw new IllegalStateException("Microphone initialization failed");}
        NoiseSuppressor noise=null;ByteArrayOutputStream pcm=new ByteArrayOutputStream();CaptureVoiceGate gate=new CaptureVoiceGate();
        try{
            recorder=input;if(!current(identity,id))return;
            if(finishRequested.get()!=id){
            if(NoiseSuppressor.isAvailable())try{noise=NoiseSuppressor.create(input.getAudioSessionId());if(noise!=null)noise.setEnabled(true);}catch(RuntimeException ignored){}
            input.startRecording();Log.i("RerunXRVoice","stage=capture_started generation="+id);emit(identity,"listening",id,null);short[] samples=new short[320];
            while(current(identity,id)&&finishRequested.get()!=id&&pcm.size()<rate*2*30){
                int count;try{count=input.read(samples,0,samples.length,AudioRecord.READ_BLOCKING);}catch(RuntimeException error){if(finishRequested.get()==id)break;throw error;}
                if(count<0){if(!current(identity,id))return;if(finishRequested.get()==id)break;throw new IllegalStateException("Microphone read failed");}
                if(count==0)continue;gate.accept(samples,count);
                for(int i=0;i<count;i++){pcm.write(samples[i]&255);pcm.write((samples[i]>>>8)&255);}
                if(gate.ended())break;
            }
            }
        }finally{try{if(noise!=null)noise.release();}finally{release(input);Log.i("RerunXRVoice","stage=capture_released generation="+id);}}
        // The microphone is already released before any terminal event can trigger TTS.
        if(!current(identity,id))return;
        if(!gate.hasSpeech()){send(event(identity,"input_empty",id).put("samples",pcm.size()/2).put("speech_frames",gate.speechFrames()).put("has_speech",false));return;}
        File directory=new File(getCacheDir(),"assistant-speech").getCanonicalFile();if(!directory.isDirectory()&&!directory.mkdirs())throw new IllegalStateException("Capture cache unavailable");
        File output=new File(directory,"capture-"+identity+"-"+id+".wav").getCanonicalFile();byte[] values=pcm.toByteArray();writeWave(output,values,rate);
        if(!current(identity,id)){output.delete();return;}
        JSONObject event=event(identity,"recording",id).put("path",output.getCanonicalPath()).put("sample_rate",rate).put("samples",values.length/2).put("speech_frames",gate.speechFrames()).put("has_speech",true);
        send(event);
    }
    private static void writeWave(File path,byte[] pcm,int rate)throws Exception{
        ByteBuffer header=ByteBuffer.allocate(44).order(ByteOrder.LITTLE_ENDIAN);
        header.putInt(0x46464952).putInt(36+pcm.length).putInt(0x45564157).putInt(0x20746d66).putInt(16).putShort((short)1).putShort((short)1).putInt(rate).putInt(rate*2).putShort((short)2).putShort((short)16).putInt(0x61746164).putInt(pcm.length);
        try(FileOutputStream output=new FileOutputStream(path)){output.write(header.array());output.write(pcm);}
    }
    private JSONObject event(String identity,String type,long id)throws Exception{return new JSONObject().put("configuration_id",identity).put("type",type).put("generation",id);}
    private void emit(String identity,String type,long id,String message){try{JSONObject value=event(identity,type,id);if(message!=null)value.put("message",message);send(value);}catch(Exception ignored){}}
    private void send(JSONObject value){
        Log.i("RerunXRVoice","stage=terminal_or_status generation="+value.optLong("generation",-1)+" type="+value.optString("type")+" samples="+value.optLong("samples",0));
        if(!configurationId.equals(value.optString("configuration_id")))return;
        try{Messenger target=replies;if(target==null)return;Message message=Message.obtain(null,1);Bundle data=new Bundle();data.putString("json",value.toString());data.putString("configuration_id",value.optString("configuration_id"));data.putLong("generation",value.optLong("generation",-1));message.setData(data);target.send(message);}catch(Exception ignored){cancel();}
    }
}
