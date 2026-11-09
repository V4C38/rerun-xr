package io.rerun.xr.assistant;

import java.io.File;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.Arrays;
import java.util.Collections;
import org.json.JSONArray;
import org.json.JSONObject;

/** Executes production tokenizer and sampling policy against independent official-export vectors. */
public final class ChatterboxCheck {
    public static void main(String[] args) throws Exception {
        File tokenizerFile = new File(args[0]);
        JSONObject reference = new JSONObject(new String(Files.readAllBytes(new File(args[1]).toPath()), StandardCharsets.UTF_8));
        if (!SpeechPack.hash(tokenizerFile).equals(reference.getString("tokenizer_sha256"))) throw new AssertionError("Tokenizer identity");
        ChatterboxTokenizer tokenizer = new ChatterboxTokenizer(tokenizerFile);
        JSONArray vectors = reference.getJSONArray("vectors"); int checks = 0;
        for (int i = 0; i < vectors.length(); i++) {
            JSONObject row = vectors.getJSONObject(i); long[] actual = tokenizer.encode(row.getString("text")); JSONArray expected = row.getJSONArray("ids");
            if (actual.length != expected.length()) throw new AssertionError("Tokenizer count " + row.getString("text") + " " + Arrays.toString(actual));
            for (int j = 0; j < actual.length; j++) if (actual[j] != expected.getLong(j)) throw new AssertionError("Tokenizer mismatch " + row.getString("text") + " at " + j);
            checks++;
        }
        if (ChatterboxEngine.selectToken(new float[]{1, 1}, Collections.emptyList()) != 0) throw new AssertionError("Greedy tie order"); checks++;
        if (ChatterboxEngine.selectToken(new float[]{1.19f, 1}, Arrays.asList(0L, 0L)) != 1) throw new AssertionError("Positive repetition penalty"); checks++;
        if (ChatterboxEngine.selectToken(new float[]{-1, -1.1f}, Collections.singletonList(0L)) != 1) throw new AssertionError("Negative repetition penalty"); checks++;
        if (ChatterboxEngine.selectToken(new float[]{1.43f, 1}, Arrays.asList(0L, 0L)) != 0) throw new AssertionError("Penalty applied more than once"); checks++;
        try { ChatterboxEngine.selectToken(new float[]{Float.NaN}, Collections.emptyList()); throw new AssertionError("NaN accepted"); } catch (IllegalStateException expected) { checks++; }
        try { ChatterboxEngine.selectToken(new float[]{1}, Collections.singletonList(1L)); throw new AssertionError("Out of bounds token accepted"); } catch (IllegalStateException expected) { checks++; }
        try { tokenizer.encode(""); throw new AssertionError("Empty text accepted"); } catch (IllegalArgumentException expected) { checks++; }
        try { tokenizer.encode(String.join("", Collections.nCopies(513, "a"))); throw new AssertionError("Long text accepted"); } catch (IllegalArgumentException expected) { checks++; }
        System.out.println("PASS\t" + checks + "\tChatterbox official tokenizer and greedy sampling vectors");
    }
}
