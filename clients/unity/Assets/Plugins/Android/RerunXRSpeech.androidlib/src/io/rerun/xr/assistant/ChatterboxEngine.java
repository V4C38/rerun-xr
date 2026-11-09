package io.rerun.xr.assistant;

import ai.onnxruntime.OnnxTensor;
import ai.onnxruntime.OrtEnvironment;
import ai.onnxruntime.OrtSession;
import java.io.File;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.nio.LongBuffer;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.CancellationException;
import java.util.function.BooleanSupplier;
import org.json.JSONArray;
import org.json.JSONObject;

/** Official q8 Chatterbox Turbo greedy decoder; PCM remains owned by the existing client. */
final class ChatterboxEngine implements AutoCloseable {
    static final int SAMPLE_RATE = 24000, START = 6561, STOP = 6562, SILENCE = 4299;
    private final SpeechPack pack;
    private final JSONObject config;
    private final ChatterboxTokenizer tokenizer;
    private final int maximumTokens;
    private final Object runLock = new Object();
    private OrtEnvironment environment;
    private OrtSession embed, language, decoder;
    private OnnxTensor conditioning, prompt, speaker, features;
    private OrtSession.RunOptions activeRun;
    private long[] promptTokens;
    private final List<String> cacheNames = new ArrayList<>();

    ChatterboxEngine(SpeechPack pack) throws Exception {
        this.pack = pack; config = pack.config.getJSONObject("tts").getJSONObject("chatterbox");
        maximumTokens = config.optInt("max_new_tokens", 512);
        if (maximumTokens < 1 || maximumTokens > 512 || config.optDouble("repetition_penalty", 1.2) != 1.2 || !"greedy".equals(config.optString("sampling", "greedy")) || config.optInt("sample_rate", SAMPLE_RATE) != SAMPLE_RATE) throw new IllegalArgumentException("Unsupported Chatterbox decoding policy");
        tokenizer = new ChatterboxTokenizer(new File(pack.path(config.getString("tokenizer"))));
    }

    private void load() throws Exception {
        if (language != null) return;
        environment = OrtEnvironment.getEnvironment();
        try (OrtSession.SessionOptions options = new OrtSession.SessionOptions()) {
            int threads = config.optInt("threads", 2); if (threads < 1 || threads > 8) throw new IllegalArgumentException("Invalid Chatterbox thread count");
            options.setIntraOpNumThreads(threads); options.setInterOpNumThreads(1);
            options.setOptimizationLevel(OrtSession.SessionOptions.OptLevel.ALL_OPT);
            // Autoregressive shapes grow each step; retaining a memory pattern is unhelpful.
            options.setMemoryPatternOptimization(false);
            embed = environment.createSession(pack.path(config.getString("embed_tokens")), options);
            language = environment.createSession(pack.path(config.getString("language_model")), options);
            decoder = environment.createSession(pack.path(config.getString("conditional_decoder")), options);
            for (int layer = 0; layer < 24; layer++) for (String suffix : new String[]{"key", "value"}) cacheNames.add("past_key_values." + layer + "." + suffix);
            if (language.getNumInputs() != cacheNames.size() + 3 || !language.getInputNames().containsAll(cacheNames)) throw new IllegalArgumentException("Unsupported Chatterbox graph inputs");
            JSONObject values = config.getJSONObject("conditioning");
            conditioning = tensor(values.getJSONObject("cond_emb"), "float32", new long[]{1, 151, 1024});
            prompt = tensor(values.getJSONObject("prompt_token"), "int64", new long[]{1, 250});
            speaker = tensor(values.getJSONObject("speaker_embeddings"), "float32", new long[]{1, 192});
            features = tensor(values.getJSONObject("speaker_features"), "float32", new long[]{1, 499, 80});
            LongBuffer tokens = prompt.getLongBuffer(); promptTokens = new long[tokens.remaining()]; tokens.get(promptTokens);
        } catch (Exception | Error error) { close(); throw error; }
    }

    /** Called from the service's cancellation thread; never closes a running native session. */
    void cancel() {
        synchronized (runLock) { if (activeRun != null) try { activeRun.setTerminate(true); } catch (Exception ignored) { } }
    }

    float[] generate(String text, BooleanSupplier current) throws Exception {
        return generate(text, current, null);
    }

    // Optional observer records actual generated IDs for parity qualification; it cannot supply IDs.
    float[] generate(String text, BooleanSupplier current, java.util.function.Consumer<long[]> tokenObserver) throws Exception {
        check(current); long[] inputIds = tokenizer.encode(text); load(); check(current);
        try (OrtSession.RunOptions run = new OrtSession.RunOptions()) {
            OrtSession.Result previous = null;
            List<OnnxTensor> emptyCaches = new ArrayList<>();
            List<Long> generated = new ArrayList<>(); generated.add((long)START);
            long length = 0; boolean ended = false;
            synchronized (runLock) { activeRun = run; }
            try {
                for (int step = 0; step < maximumTokens; step++) {
                    check(current);
                    try (OnnxTensor ids = longs(inputIds, new long[]{1, inputIds.length});
                         OrtSession.Result embedded = embed.run(single("input_ids", ids), run)) {
                        OnnxTensor embedding = (OnnxTensor)embedded.get(0), joined = null;
                        try {
                            if (step == 0) {
                                FloatBuffer reference = conditioning.getFloatBuffer(), words = embedding.getFloatBuffer();
                                FloatBuffer buffer = directFloats(reference.remaining() + words.remaining()); buffer.put(reference).put(words).flip();
                                long rows = conditioning.getInfo().getShape()[1] + embedding.getInfo().getShape()[1];
                                joined = OnnxTensor.createTensor(environment, buffer, new long[]{1, rows, 1024}); embedding = joined; length = rows;
                            } else length++;
                            long rows = embedding.getInfo().getShape()[1];
                            long[] mask = new long[(int)length], positions = new long[(int)rows];
                            java.util.Arrays.fill(mask, 1); for (int i = 0; i < rows; i++) positions[i] = length - rows + i;
                            try (OnnxTensor attention = longs(mask, new long[]{1, length}); OnnxTensor position = longs(positions, new long[]{1, rows})) {
                                Map<String, OnnxTensor> inputs = new LinkedHashMap<>();
                                inputs.put("inputs_embeds", embedding); inputs.put("attention_mask", attention); inputs.put("position_ids", position);
                                for (String name : cacheNames) {
                                    OnnxTensor cached;
                                    if (previous == null) { cached = OnnxTensor.createTensor(environment, directFloats(0), new long[]{1,16,0,64}); emptyCaches.add(cached); }
                                    else cached = (OnnxTensor)previous.get(name.replace("past_key_values.", "present.")).orElseThrow(() -> new IllegalStateException("Missing Chatterbox cache output"));
                                    inputs.put(name, cached);
                                }
                                // Native cache tensors are passed directly. Keep their owning Result alive until run returns.
                                OrtSession.Result next = language.run(inputs, run);
                                if (previous != null) previous.close(); previous = next;
                                for (OnnxTensor empty : emptyCaches) empty.close(); emptyCaches.clear();
                                check(current);
                                OnnxTensor logits = (OnnxTensor)next.get("logits").orElseThrow(() -> new IllegalStateException("Missing Chatterbox logits"));
                                int vocabulary = (int)logits.getInfo().getShape()[2];
                                FloatBuffer scores = logits.getFloatBuffer(); scores.position(scores.limit() - vocabulary);
                                float[] last = new float[vocabulary]; scores.get(last);
                                int token = selectToken(last, generated);
                                generated.add((long)token); inputIds = new long[]{token};
                                if (token == STOP) { ended = true; break; }
                            }
                        } finally { if (joined != null) joined.close(); }
                    }
                }
                if (!ended) throw new IllegalStateException("Local speech reached its token limit without completing");
                check(current);
                if (tokenObserver != null) { long[] trace = new long[generated.size()]; for (int i = 0; i < trace.length; i++) trace[i] = generated.get(i); tokenObserver.accept(trace); }
                long[] speech = new long[promptTokens.length + generated.size() - 2 + 3];
                System.arraycopy(promptTokens, 0, speech, 0, promptTokens.length);
                for (int i = 1; i < generated.size() - 1; i++) speech[promptTokens.length + i - 1] = generated.get(i);
                java.util.Arrays.fill(speech, speech.length - 3, speech.length, SILENCE);
                if (previous != null) { previous.close(); previous = null; }
                try (OnnxTensor tokens = longs(speech, new long[]{1, speech.length})) {
                    Map<String, OnnxTensor> inputs = new LinkedHashMap<>(); inputs.put("speech_tokens", tokens); inputs.put("speaker_embeddings", speaker); inputs.put("speaker_features", features);
                    try (OrtSession.Result result = decoder.run(inputs, run)) {
                        check(current); FloatBuffer values = ((OnnxTensor)result.get(0)).getFloatBuffer();
                        if (values.remaining() <= 0 || values.remaining() > SAMPLE_RATE * 45) throw new IllegalStateException("Chatterbox audio exceeds bound");
                        float[] samples = new float[values.remaining()]; values.get(samples); return samples;
                    }
                }
            } finally {
                if (previous != null) previous.close(); for (OnnxTensor empty : emptyCaches) empty.close();
                synchronized (runLock) { if (activeRun == run) activeRun = null; }
            }
        }
    }

    static int selectToken(float[] scores, List<Long> generated) {
        // Apply the penalty once per distinct generated ID, including the initial START token.
        boolean[] seen = new boolean[scores.length];
        for (long token : generated) { if (token < 0 || token >= scores.length) throw new IllegalStateException("Invalid generated speech token"); seen[(int)token] = true; }
        int best = -1; float maximum = -Float.MAX_VALUE;
        for (int i = 0; i < scores.length; i++) {
            float value = scores[i]; if (!Float.isFinite(value)) throw new IllegalStateException("Invalid speech logits");
            if (seen[i]) value = value < 0 ? value * 1.2f : value / 1.2f;
            if (best < 0 || value > maximum) { maximum = value; best = i; }
        }
        return best;
    }

    private OnnxTensor tensor(JSONObject value, String dtype, long[] expected) throws Exception {
        if (!dtype.equals(value.getString("dtype"))) throw new IllegalArgumentException("Invalid conditioning dtype");
        JSONArray shape = value.getJSONArray("shape"); if (shape.length() != expected.length) throw new IllegalArgumentException("Invalid conditioning rank");
        long count = 1; for (int i = 0; i < expected.length; i++) { if (shape.getLong(i) != expected[i]) throw new IllegalArgumentException("Invalid selected voice conditioning shape"); count *= expected[i]; }
        File file = new File(pack.path(value.getString("path"))); long size = count * (dtype.equals("int64") ? 8 : 4);
        if (file.length() != size || size > 4 * 1024 * 1024) throw new IllegalArgumentException("Invalid conditioning length");
        ByteBuffer data = ByteBuffer.allocateDirect((int)size).order(ByteOrder.LITTLE_ENDIAN); data.put(Files.readAllBytes(file.toPath())).flip();
        if (dtype.equals("int64")) return OnnxTensor.createTensor(environment, data.asLongBuffer(), expected);
        FloatBuffer floats = data.asFloatBuffer(); for (int i = 0; i < floats.limit(); i++) if (!Float.isFinite(floats.get(i))) throw new IllegalArgumentException("Invalid conditioning values");
        return OnnxTensor.createTensor(environment, floats, expected);
    }
    private OnnxTensor longs(long[] values, long[] shape) throws Exception { LongBuffer data = ByteBuffer.allocateDirect(values.length * 8).order(ByteOrder.nativeOrder()).asLongBuffer(); data.put(values).flip(); return OnnxTensor.createTensor(environment, data, shape); }
    private static FloatBuffer directFloats(int count) { return ByteBuffer.allocateDirect(count * 4).order(ByteOrder.nativeOrder()).asFloatBuffer(); }
    private static Map<String, OnnxTensor> single(String name, OnnxTensor value) { Map<String, OnnxTensor> result = new LinkedHashMap<>(); result.put(name, value); return result; }
    private static void check(BooleanSupplier current) { if (!current.getAsBoolean()) throw new CancellationException("Speech request canceled"); }
    @Override public void close() {
        cancel();
        for (AutoCloseable value : new AutoCloseable[]{conditioning, prompt, speaker, features, embed, language, decoder}) if (value != null) try { value.close(); } catch (Exception ignored) { }
        conditioning = prompt = speaker = features = null; embed = language = decoder = null; cacheNames.clear();
        // OrtEnvironment is shared with future sessions in this worker process.
    }
}
