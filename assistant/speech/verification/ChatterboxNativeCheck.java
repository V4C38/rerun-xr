package io.rerun.xr.assistant;

import java.io.File;
import java.io.FileOutputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.util.concurrent.CancellationException;
import org.json.JSONObject;

/** Real production engine on the host's official ORT JNI; never represents Android execution. */
public final class ChatterboxNativeCheck {
    public static void main(String[] args) throws Exception {
        SpeechPack pack = new SpeechPack(new File(args[0]), args[1]);
        JSONObject config = pack.config.getJSONObject("tts").getJSONObject("chatterbox");
        if (args.length > 4) config.put("threads", Integer.parseInt(args[4]));
        try (ChatterboxEngine engine = new ChatterboxEngine(pack)) {
            try { engine.generate("This canceled request must not load a model.", () -> false); throw new AssertionError("Canceled request returned audio"); }
            catch (CancellationException expected) { System.out.println("PASS\tcanceled_before_load"); }
            if (args.length < 4) return;
            long[][] tokens = new long[1][];
            long began = System.nanoTime(); float[] samples = engine.generate(args[2], () -> true, values -> tokens[0] = values); double elapsed = (System.nanoTime() - began) / 1e9;
            double square = 0; int clipped = 0;
            for (float value : samples) { if (!Float.isFinite(value)) throw new AssertionError("Non-finite audio"); square += value * value; if (Math.abs(value) >= .99f) clipped++; }
            double rms = Math.sqrt(square / samples.length);
            if (samples.length == 0 || samples.length > 45 * 24000 || rms < .00001 || rms > .8 || clipped > samples.length / 50) throw new AssertionError("Invalid speech output");
            File output = new File(args[3]); ByteBuffer data = ByteBuffer.allocate(44 + samples.length * 2).order(ByteOrder.LITTLE_ENDIAN);
            data.putInt(0x46464952).putInt(36 + samples.length * 2).putInt(0x45564157).putInt(0x20746d66).putInt(16).putShort((short)1).putShort((short)1).putInt(24000).putInt(48000).putShort((short)2).putShort((short)16).putInt(0x61746164).putInt(samples.length * 2);
            for (float sample : samples) data.putShort((short)Math.max(-32768, Math.min(32767, (int)Math.floor(sample * 32768.0))));
            try (FileOutputStream stream = new FileOutputStream(output)) { stream.write(data.array()); }
            JSONObject report = new JSONObject().put("scope", "actual production Java engine, host ORT JNI; not Android/headset execution").put("text", args[2]).put("threads", config.optInt("threads",2)).put("token_ids",new org.json.JSONArray(tokens[0])).put("samples", samples.length).put("sample_rate",24000).put("duration_seconds",samples.length/24000.0).put("seconds",elapsed).put("real_time_factor",elapsed/(samples.length/24000.0)).put("rms",rms).put("sha256", SpeechPack.hash(output));
            System.out.println(report.toString(2));
            // An actual running JNI operation must stop without returning a second utterance.
            java.util.concurrent.atomic.AtomicBoolean current = new java.util.concurrent.atomic.AtomicBoolean(true);
            Thread cancellation = new Thread(() -> { try { Thread.sleep(100); } catch (InterruptedException ignored) { } current.set(false); engine.cancel(); });
            cancellation.start(); long cancelBegan = System.nanoTime();
            try { engine.generate("This interrupted utterance must never reach playback.", current::get); throw new AssertionError("Running canceled request returned audio"); }
            catch (CancellationException | ai.onnxruntime.OrtException expected) { if (current.get()) throw expected; }
            finally { cancellation.join(); }
            double canceledIn = (System.nanoTime() - cancelBegan) / 1e9;
            if (canceledIn > 10) throw new AssertionError("Cancellation exceeded bounded host timeout");
            System.out.println("PASS\tterminated_native_run\t" + canceledIn);
        }
    }
}
