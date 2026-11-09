package io.rerun.xr.assistant;

import android.app.Service;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.MediaRecorder;
import android.media.AudioTimestamp;
import android.os.Bundle;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.Message;
import android.os.Messenger;
import android.os.SystemClock;
import java.io.File;
import java.io.FileOutputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.lang.reflect.Constructor;
import java.lang.reflect.Method;
import java.lang.reflect.Proxy;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicLong;
import org.json.JSONArray;
import org.json.JSONObject;

/** Local ASR/Kokoro and Chatterbox ONNX inference. Missing libraries/assets fail visibly. */
public final class LocalSpeechService extends Service {
    private final AtomicLong generation = new AtomicLong(-1);
    private final ThreadPoolExecutor worker = new ThreadPoolExecutor(1, 1, 10, TimeUnit.SECONDS, new ArrayBlockingQueue<>(2));
    private volatile AudioRecord recorder;
    private volatile boolean finishCapture;
    private volatile Messenger replies;
    private volatile String configurationId="";
    private final ThreadLocal<String> requestConfiguration=new ThreadLocal<>();
    private Object recognizer, tts;
    private volatile ChatterboxEngine englishTts;
    private SpeechPack pack;
    private final Messenger receiver = new Messenger(new Handler(Looper.getMainLooper()) {
        @Override public void handleMessage(Message message) {
            try {
                JSONObject command = new JSONObject(message.getData().getString("json", "{}")); String op = command.getString("op");
                final String identity=command.getString("configuration_id");
                if(op.equals("configure")){configurationId=identity;replies=message.replyTo;}
                else if(!identity.equals(configurationId))return;
                if (op.equals("cancel")) { cancel(); return; }
                if (op.equals("finish")) { if (generation.get() == command.getLong("generation")) finishCapture = true; return; }
                cancel(); final long id = command.optLong("generation", -1); generation.set(id);
                worker.getQueue().clear();
                worker.execute(() -> {
                    requestConfiguration.set(identity);
                    try {
                        if (op.equals("configure")) configure(command);
                        else if (pack == null) throw new IllegalStateException("Validated local speech pack is unavailable");
                        else if (op.equals("listen")) listen(id);
                        else if (op.equals("speak")) speak(command, id);
                        else throw new IllegalArgumentException("Unknown local speech operation");
                    } catch (Throwable error) { report(op.equals("configure")?"configuration_error":"error", id, error.getMessage() == null ? error.getClass().getSimpleName() : error.getMessage()); }
                    finally{requestConfiguration.remove();}
                });
            } catch (Throwable error) { report("error", -1, "Invalid local speech request"); }
        }
    });
    @Override public IBinder onBind(Intent intent) { return receiver.getBinder(); }
    @Override public boolean onUnbind(Intent intent) { cancel(); stopSelf(); return false; }
    @Override public void onDestroy() {
        cancel(); worker.getQueue().clear();
        worker.execute(() -> { release(recognizer); release(tts); recognizer = tts = null; if (englishTts != null) englishTts.close(); englishTts = null; });
        worker.shutdown(); super.onDestroy();
    }
    private void cancel() {
        generation.set(-1); finishCapture = true;
        ChatterboxEngine english = englishTts; if (english != null) english.cancel();
        AudioRecord current = recorder; if (current != null) try { current.stop(); } catch (RuntimeException ignored) { }
    }
    private void configure(JSONObject command) throws Exception {
        File root = new File(command.getString("root")).getCanonicalFile();
        File appRoot = getFilesDir().getParentFile().getCanonicalFile();
        if (!root.toPath().startsWith(appRoot.toPath())) throw new IllegalArgumentException("Speech packs must be in app-private storage");
        SpeechPack candidate = new SpeechPack(root, command.getString("manifest_sha256"));
        File oldDirectory = new File(getCacheDir(), "assistant-speech");
        File[] oldFiles = oldDirectory.listFiles(); if (oldFiles != null) for (File old : oldFiles) if (old.getName().matches("utterance-[0-9]+\\.wav")) old.delete();
        release(recognizer); release(tts); recognizer = tts = null; if (englishTts != null) englishTts.close(); englishTts = null; pack = null;
        Object asrConfig = create("OnlineRecognizerConfig"); Object feature = create("FeatureConfig"); call(feature, "setSampleRate", 16000); call(asrConfig, "setFeatConfig", feature);
        Object models = create("OnlineModelConfig"); Object transducer = create("OnlineTransducerModelConfig"); JSONObject a = candidate.config.getJSONObject("asr");
        call(transducer, "setEncoder", candidate.path(a.getString("encoder"))); call(transducer, "setDecoder", candidate.path(a.getString("decoder"))); call(transducer, "setJoiner", candidate.path(a.getString("joiner")));
        call(models, "setTransducer", transducer); call(models, "setTokens", candidate.path(a.getString("tokens"))); call(models, "setNumThreads", 2); call(models, "setProvider", "cpu"); call(asrConfig, "setModelConfig", models); call(asrConfig, "setEnableEndpoint", true);
        call(models,"setModelType","zipformer");call(asrConfig,"setDecodingMethod","modified_beam_search");call(asrConfig,"setMaxActivePaths",4);
        Object voiceConfig = create("OfflineTtsConfig"); Object voiceModels = create("OfflineTtsModelConfig"); Object kokoro = create("OfflineTtsKokoroModelConfig"); JSONObject v = candidate.config.getJSONObject("tts");
        call(kokoro, "setModel", candidate.path(v.getString("model"))); call(kokoro, "setVoices", candidate.path(v.getString("voices"))); call(kokoro, "setTokens", candidate.path(v.getString("tokens"))); call(kokoro, "setDataDir", candidate.directory(v.getString("data_dir"))); call(kokoro, "setLexicon", candidate.paths(v.getJSONArray("lexicons"))); call(kokoro, "setLang", v.getString("lang"));
        call(voiceModels, "setKokoro", kokoro); call(voiceModels, "setNumThreads", 2); call(voiceModels, "setProvider", "cpu"); call(voiceConfig, "setModel", voiceModels);
        if (v.has("rule_fsts")) call(voiceConfig, "setRuleFsts", candidate.paths(v.getJSONArray("rule_fsts")));
        try {
            recognizer = create("OnlineRecognizer", null, asrConfig); tts = create("OfflineTts", null, voiceConfig);
            String backend = v.optString("english_backend", "kokoro");
            if (backend.equals("chatterbox_turbo_onnx")) englishTts = new ChatterboxEngine(candidate);
            else if (!backend.equals("kokoro")) throw new IllegalArgumentException("Unsupported local English speech backend");
            pack = candidate; report("ready", -1, "Local English/Mandarin speech ready");
        } catch (Exception error) { release(recognizer); release(tts); recognizer = tts = null; if (englishTts != null) englishTts.close(); englishTts = null; throw error; }
    }
    private void listen(long id) throws Exception {
        if (checkSelfPermission("android.permission.RECORD_AUDIO") != PackageManager.PERMISSION_GRANTED) throw new SecurityException("Microphone permission is required");
        if (generation.get() != id) return;
        final int rate = 16000; int minimum = AudioRecord.getMinBufferSize(rate, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT);
        if (minimum <= 0) throw new IllegalStateException("16 kHz microphone input is unavailable");
        AudioRecord input = new AudioRecord(MediaRecorder.AudioSource.VOICE_RECOGNITION, rate, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, Math.max(minimum * 2, 6400));
        if (input.getState() != AudioRecord.STATE_INITIALIZED) { input.release(); throw new IllegalStateException("Microphone initialization failed"); }
        Object stream = null;recorder = input; finishCapture = false; long began = 0,hardwareOrigin=-1;String previous = "";AudioTimestamp clock=new AudioTimestamp();boolean clockUnsupported=false;
        try {
            stream = call(recognizer, "createStream", "");
            // Warm up finite left context for short English utterances, without discarding speech.
            call(stream, "acceptWaveform", new float[rate], rate); while ((boolean) call(recognizer, "isReady", stream)) call(recognizer, "decode", stream);
            if (generation.get() != id) return;
            began=SystemClock.elapsedRealtimeNanos();input.startRecording(); report("listening", id, ""); short[] samples = new short[1600];
            while (generation.get() == id && !finishCapture && SystemClock.elapsedRealtimeNanos() - began < 30_000_000_000L) {
                int count = input.read(samples, 0, samples.length); if (count < 0) throw new IllegalStateException("Microphone read failed");
                if(hardwareOrigin<0&&!clockUnsupported)try{int clockStatus=input.getTimestamp(clock,AudioTimestamp.TIMEBASE_BOOTTIME);if(clockStatus==AudioRecord.ERROR_BAD_VALUE)clockUnsupported=true;else if(clockStatus==AudioRecord.SUCCESS&&clock.framePosition>0&&clock.nanoTime>0){long origin=clock.nanoTime-clock.framePosition*1000000000L/rate;if(Math.abs(origin-began)<500000000L)hardwareOrigin=origin;}}catch(RuntimeException ignored){clockUnsupported=true;}
                float[] values = new float[count]; for (int i = 0; i < count; i++) values[i] = samples[i] / 32768f;
                call(stream, "acceptWaveform", values, rate); while ((boolean) call(recognizer, "isReady", stream)) call(recognizer, "decode", stream);
                Object result = call(recognizer, "getResult", stream); String text = (String) call(result, "getText");
                if (!text.equals(previous)) { report("partial", id, text); previous = text; }
                if (!text.isEmpty() && (boolean) call(recognizer, "isEndpoint", stream)) break;
            }
            if (generation.get() != id) return;
            call(stream, "acceptWaveform", new float[12800], rate);call(stream, "inputFinished"); while ((boolean) call(recognizer, "isReady", stream)) call(recognizer, "decode", stream);
            Object result = call(recognizer, "getResult", stream);
            JSONObject event = event("transcript", id).put("text", call(result, "getText")).put("capture_started_ns", Long.toString(hardwareOrigin>=0?hardwareOrigin:began)).put("capture_timing_kind",hardwareOrigin>=0?"hardware_frame_clock":"estimated_start_call").put("capture_uncertainty_seconds",hardwareOrigin>=0?.01:1);
            event.put("tokens", new JSONArray((String[]) call(result, "getTokens")));
            float[] times = (float[]) call(result, "getTimestamps"); JSONArray timestamps = new JSONArray(); for (float value : times) timestamps.put(Math.max(0, value - 1)); event.put("token_seconds", timestamps).put("left_context_seconds",1); emit(event);
        } finally { if (recorder == input) recorder = null; try { input.stop(); } catch (RuntimeException ignored) { } input.release(); release(stream); }
    }
    private void speak(JSONObject command, long id) throws Exception {
        String text = command.getString("text").replace('\u2019', '\'').replace('\u2018', '\''); String language = command.getString("language");
        if (text.trim().isEmpty() || text.length() > 512 || !(language.equals("en") || language.equals("zh"))) throw new IllegalArgumentException("Invalid local speech text/language");
        String[] digits = language.equals("zh") ? new String[]{"零","一","二","三","四","五","六","七","八","九"} : new String[]{"zero","one","two","three","four","five","six","seven","eight","nine"};
        StringBuilder normalized = new StringBuilder(); for (int i = 0; i < text.length(); i++) { char c = text.charAt(i); if (c >= '0' && c <= '9') normalized.append(' ').append(digits[c - '0']).append(' '); else if (c == '.' && i > 0 && i + 1 < text.length() && Character.isDigit(text.charAt(i - 1)) && Character.isDigit(text.charAt(i + 1))) normalized.append(language.equals("zh") ? "点" : " point "); else normalized.append(c); } text = SpeechTextNormalization.terminal(normalized.toString(),language);
        if (generation.get() != id) return;
        float[] values; int rate;
        ChatterboxEngine english = englishTts;
        if (language.equals("en") && english != null) {
            values = english.generate(text, () -> generation.get() == id); rate = ChatterboxEngine.SAMPLE_RATE;
        } else {
            pack.requirePronunciations(text);
            int speaker = pack.config.getJSONObject("tts").getInt(language.equals("zh") ? "zh_speaker" : "en_speaker");
            Class<?> function = Class.forName("kotlin.jvm.functions.Function1");
            Object callback = Proxy.newProxyInstance(function.getClassLoader(), new Class<?>[]{function}, (proxy, method, args) -> { if (method.getName().equals("invoke")) return generation.get() == id ? 1 : 0; if (method.getName().equals("toString")) return "LocalSpeechCancellation"; if (method.getName().equals("hashCode")) return 0; return false; });
            Object audio = call(tts, "generateWithCallback", text, speaker, 1.0f, callback);
            values = (float[]) call(audio, "getSamples"); rate = (int) call(audio, "getSampleRate");
        }
        if (generation.get() != id) return;
        if (rate < 8000 || rate > 96000 || values.length == 0 || values.length > rate * 45) throw new IllegalStateException("Generated speech exceeds output bounds");
        // Never save/play a numerical failure or rail-pinned quantized output.
        double energy = 0; int clipped = 0;
        for (float value : values) { if (!Float.isFinite(value)) throw new IllegalStateException("Local speech generated invalid audio"); energy += value * value; if (Math.abs(value) >= .99f) clipped++; }
        double rms = Math.sqrt(energy / values.length);
        if (rms < .00001 || rms > .8 || clipped > values.length / 50) throw new IllegalStateException("Local speech audio quality check failed");
        File directory = new File(getCacheDir(), "assistant-speech"); if (!directory.exists() && !directory.mkdirs()) throw new IllegalStateException("Speech cache unavailable");
        File output = new File(directory, "utterance-" + id + ".wav");
        saveWave(output, values, rate);
        if (generation.get() != id) { output.delete(); return; }
        emit(event("audio", id).put("path", output.getPath()).put("sample_rate", rate).put("samples", values.length));
    }
    private static void saveWave(File output, float[] samples, int rate) throws Exception {
        ByteBuffer header = ByteBuffer.allocate(44).order(ByteOrder.LITTLE_ENDIAN);
        header.putInt(0x46464952).putInt(36 + samples.length * 2).putInt(0x45564157).putInt(0x20746d66).putInt(16).putShort((short)1).putShort((short)1).putInt(rate).putInt(rate * 2).putShort((short)2).putShort((short)16).putInt(0x61746164).putInt(samples.length * 2);
        try (FileOutputStream stream = new FileOutputStream(output)) {
            stream.write(header.array()); ByteBuffer block = ByteBuffer.allocate(8192).order(ByteOrder.LITTLE_ENDIAN);
            for (float sample : samples) {
                block.putShort((short)Math.max(-32768, Math.min(32767, (int)Math.floor(sample * 32768.0))));
                if (!block.hasRemaining()) { stream.write(block.array()); block.clear(); }
            }
            if (block.position() > 0) stream.write(block.array(), 0, block.position());
        }
    }
    private static Object create(String name, Object... args) throws Exception {
        Class<?> type = Class.forName("com.k2fsa.sherpa.onnx." + name);
        for (Constructor<?> constructor : type.getConstructors()) if (matches(constructor.getParameterTypes(), args)) return constructor.newInstance(args);
        throw new NoSuchMethodException(name);
    }
    private static Object call(Object instance, String name, Object... args) throws Exception {
        for (Method method : instance.getClass().getMethods()) if (method.getName().equals(name) && matches(method.getParameterTypes(), args)) return method.invoke(instance, args);
        throw new NoSuchMethodException(name);
    }
    private static boolean matches(Class<?>[] parameters, Object[] args) {
        if (parameters.length != args.length) return false;
        for (int i = 0; i < args.length; i++) {
            if (args[i] == null) { if (parameters[i].isPrimitive()) return false; continue; }
            Class<?> expected = parameters[i]; if (expected == int.class) expected = Integer.class; if (expected == long.class) expected = Long.class; if (expected == boolean.class) expected = Boolean.class; if (expected == float.class) expected = Float.class;
            if (!expected.isInstance(args[i])) return false;
        }
        return true;
    }
    private static void release(Object object) { if (object != null) try { call(object, "release"); } catch (Exception ignored) { } }
    private JSONObject event(String type, long id) throws Exception { String identity=requestConfiguration.get();return new JSONObject().put("type", type).put("generation", id).put("configuration_id",identity==null?configurationId:identity); }
    private void report(String type, long id, String message) { try { emit(event(type, id).put("message", message == null ? "Local speech failed" : message)); } catch (Exception ignored) { } }
    private void emit(JSONObject value) {
        if(!configurationId.equals(value.optString("configuration_id")))return;
        try { Messenger target = replies; if (target == null) return; Message message = Message.obtain(null, 1); Bundle data = new Bundle(); data.putString("json", value.toString()); message.setData(data); target.send(message); }
        catch (Exception ignored) { cancel(); }
    }
}
