package io.rerun.xr.assistant;

import android.app.Activity;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.ServiceConnection;
import android.os.Bundle;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.Message;
import android.os.Messenger;
import android.media.AudioManager;
import android.media.AudioAttributes;
import android.media.AudioFocusRequest;
import java.util.UUID;
import java.io.File;
import java.io.IOException;
import java.util.concurrent.ArrayBlockingQueue;
import org.json.JSONObject;

/** Main-process transport. Every worker callback is fenced to one configuration identity. */
public final class SpeechBridge {
    private final Activity activity;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final ArrayBlockingQueue<String> events = new ArrayBlockingQueue<>(32);
    private volatile Messenger service;
    private volatile boolean bound, disposed;
    private volatile String configurationId = UUID.randomUUID().toString(), pendingConfiguration;
    private volatile long pendingListen=-1,pendingFinish=-1,captureGeneration=-1;
    private int reconnectAttempts;
    private volatile AudioFocusRequest audioFocus;
    private volatile long audioGeneration=-1;
    private final Messenger replies = new Messenger(new Handler(Looper.getMainLooper()) {
        @Override public void handleMessage(Message message) {
            // Fence the transport envelope before decoding an untrusted/stale callback body.
            String identity=message.getData().getString("configuration_id", "");
            long callbackGeneration=message.getData().getLong("generation",-1);
            if(disposed||!configurationId.equals(identity))return;
            try {
                JSONObject value = new JSONObject(message.getData().getString("json", "{}"));
                if(!identity.equals(value.optString("configuration_id"))||value.optLong("generation",-1)!=callbackGeneration)throw new IllegalArgumentException("Speech callback envelope differs");
                if (disposed || !configurationId.equals(value.optString("configuration_id"))) return;
                if (value.optString("type").equals("ready")) reconnectAttempts = 0;
                if (!events.offer(value.toString())) { events.clear(); offer("transport_error", "Local speech event queue exceeded its bound"); cancel(); }
            } catch (Exception error) { offer("decoding_error", "Invalid local speech result",callbackGeneration); }
        }
    });
    private final ServiceConnection connection = new ServiceConnection() {
        @Override public void onServiceConnected(ComponentName name, IBinder binder) {
            if (disposed) return;
            service = new Messenger(binder);
            if (pendingConfiguration != null) send(pendingConfiguration);
            long waiting=pendingListen;pendingListen=-1;if(waiting>=0&&waiting==captureGeneration){command("listen",waiting,"","en");if(pendingFinish==waiting)command("finish",waiting,"","en");}pendingFinish=-1;
        }
        @Override public void onServiceDisconnected(ComponentName name) { unavailable("Local voice worker disconnected"); }
        @Override public void onBindingDied(ComponentName name) { unavailable("Local voice worker binding ended"); }
        @Override public void onNullBinding(ComponentName name) { unavailable("Local voice worker is unavailable"); }
    };
    public SpeechBridge(Activity owner) { activity = owner; }
    public void configure(){configure("","");}
    public void configure(String root, String manifestHash) {
        try {
            configurationId = UUID.randomUUID().toString(); events.clear(); reconnectAttempts = 0;
            pendingListen=pendingFinish=captureGeneration=-1;pendingConfiguration = new JSONObject().put("op", "configure").put("configuration_id", configurationId).toString();
            main.post(() -> { if (disposed) return; if (!bound) bind(); else if (service != null) send(pendingConfiguration); });
        } catch (Exception error) { offer("configuration_error", "Local voice configuration is invalid"); }
    }
    private void bind() {
        if (disposed) return;
        bound = activity.bindService(new Intent(activity, LocalSpeechService.class), connection, Context.BIND_AUTO_CREATE);
        if (!bound) unavailable("Local voice worker could not be bound");
    }
    private void unavailable(String message) {
        service = null; offer("unavailable", message);
        if (disposed || reconnectAttempts++ >= 2) return;
        main.postDelayed(() -> {
            if (disposed || service != null) return;
            if (bound) try { activity.unbindService(connection); } catch (IllegalArgumentException ignored) { }
            bound = false; bind();
        }, 1000);
    }
    public void listen(long generation) { captureGeneration=generation;main.post(()->{if(disposed||captureGeneration!=generation)return;if(service==null)pendingListen=generation;else command("listen",generation,"","en");}); }
    public void finishListening(long generation) { main.post(()->{if(disposed||captureGeneration!=generation)return;if(service==null)pendingFinish=generation;else command("finish",generation,"","en");}); }
    public void cancel() { pendingListen=pendingFinish=captureGeneration=-1;if (service != null) command("cancel", -1, "", "en"); }
    public String captureRoot() throws IOException { return new File(activity.getCacheDir(), "assistant-speech").getCanonicalPath(); }
    public String captureIdentity() { return configurationId; }
    public String poll() { String value = events.poll(); return value == null ? "" : value; }
    public double monotonicSeconds() { return android.os.SystemClock.elapsedRealtimeNanos() / 1000000000.0; }
    public boolean requestAudioFocus(long generation) {
        AudioManager manager = (AudioManager) activity.getSystemService(Context.AUDIO_SERVICE);
        releaseAudioFocus();audioGeneration=generation;final String identity=configurationId;
        audioFocus = new AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN_TRANSIENT_MAY_DUCK)
            .setAudioAttributes(new AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ASSISTANCE_ACCESSIBILITY).setContentType(AudioAttributes.CONTENT_TYPE_SPEECH).build())
            .setAcceptsDelayedFocusGain(false).setWillPauseWhenDucked(true)
            .setOnAudioFocusChangeListener(change -> { if (change < 0&&audioGeneration==generation&&configurationId.equals(identity)) offer("error", "Speech paused because audio focus changed",generation); }, main).build();
        return manager.requestAudioFocus(audioFocus) == AudioManager.AUDIOFOCUS_REQUEST_GRANTED;
    }
    public void releaseAudioFocus() { audioGeneration=-1;AudioFocusRequest old=audioFocus;audioFocus=null;if(old!=null)((AudioManager) activity.getSystemService(Context.AUDIO_SERVICE)).abandonAudioFocusRequest(old); }
    public void dispose() {
        cancel(); releaseAudioFocus(); disposed = true;
        main.post(() -> { if (bound) try { activity.unbindService(connection); } catch (IllegalArgumentException ignored) { } bound = false; service = null; });
        events.clear();
    }
    private void command(String operation, long generation, String text, String language) {
        try { send(new JSONObject().put("op", operation).put("configuration_id", configurationId).put("generation", generation).put("text", text).put("language", language).toString()); }
        catch (Exception error) { offer("transport_error", "Local voice request failed",generation); }
    }
    private void send(String json) {
        Messenger current = service;
        if (current == null) { offer("unavailable", "Local voice worker is not ready"); return; }
        try { JSONObject envelope=new JSONObject(json);Message message = Message.obtain(null, 1); Bundle data = new Bundle(); data.putString("json", json);data.putString("configuration_id",envelope.optString("configuration_id"));data.putLong("generation",envelope.optLong("generation",-1)); message.setData(data); message.replyTo = replies; current.send(message); }
        catch (Exception error) { unavailable("Local voice worker connection failed"); }
    }
    private void offer(String type, String message) {
        offer(type,message,captureGeneration>=0?captureGeneration:audioGeneration);
    }
    private void offer(String type,String message,long generation) {
        if (disposed) return;
        try { events.offer(new JSONObject().put("type", type).put("configuration_id", configurationId).put("generation", generation).put("message", message).toString()); }
        catch (Exception ignored) { }
    }
}
