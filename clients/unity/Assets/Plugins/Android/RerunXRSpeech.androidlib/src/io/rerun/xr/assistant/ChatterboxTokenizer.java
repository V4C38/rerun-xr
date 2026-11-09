package io.rerun.xr.assistant;

import java.io.File;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.json.JSONArray;
import org.json.JSONObject;

/** The pinned export's GPT-2 byte BPE, including its two end-of-text tokens. */
final class ChatterboxTokenizer {
    private static final Pattern WORDS = Pattern.compile("'(?:s|t|re|ve|m|ll|d)| ?\\p{L}+| ?\\p{N}+| ?[^\\s\\p{L}\\p{N}]+|\\s+(?!\\S)|\\s+", Pattern.UNICODE_CHARACTER_CLASS);
    private final Map<String, Integer> vocabulary = new HashMap<>();
    private final Map<String, Integer> ranks = new HashMap<>();
    private final Map<String, Integer> special = new HashMap<>();
    private final String[] bytes = new String[256];

    ChatterboxTokenizer(File file) throws Exception {
        if (file.length() <= 0 || file.length() > 16 * 1024 * 1024) throw new IllegalArgumentException("Tokenizer exceeds bound");
        JSONObject root = new JSONObject(new String(Files.readAllBytes(file.toPath()), StandardCharsets.UTF_8));
        JSONObject model = root.getJSONObject("model"), pre = root.getJSONObject("pre_tokenizer");
        if (!"BPE".equals(model.getString("type")) || !"ByteLevel".equals(pre.getString("type")) || pre.getBoolean("add_prefix_space") || !pre.getBoolean("use_regex") || !root.isNull("normalizer")) throw new IllegalArgumentException("Unsupported tokenizer configuration");
        JSONObject vocab = model.getJSONObject("vocab");
        java.util.Iterator<String> keys = vocab.keys();
        while (keys.hasNext()) { String key = keys.next(); vocabulary.put(key, vocab.getInt(key)); }
        JSONArray merges = model.getJSONArray("merges");
        for (int i = 0; i < merges.length(); i++) {
            JSONArray pair = merges.getJSONArray(i);
            ranks.put(pair.getString(0) + "\u0000" + pair.getString(1), i);
        }
        JSONArray added = root.getJSONArray("added_tokens");
        for (int i = 0; i < added.length(); i++) {
            JSONObject token = added.getJSONObject(i);
            if (token.getBoolean("single_word") || token.getBoolean("lstrip") || token.getBoolean("rstrip")) throw new IllegalArgumentException("Unsupported special token flags");
            special.put(token.getString("content"), token.getInt("id"));
        }
        JSONArray template = root.getJSONObject("post_processor").getJSONArray("single");
        if (template.length() != 3 || !template.getJSONObject(0).has("Sequence") || !"<|endoftext|>".equals(template.getJSONObject(1).getJSONObject("SpecialToken").getString("id")) || !"<|endoftext|>".equals(template.getJSONObject(2).getJSONObject("SpecialToken").getString("id"))) throw new IllegalArgumentException("Unsupported tokenizer template");
        int next = 256;
        for (int i = 0; i < 256; i++) {
            boolean printable = (i >= 33 && i <= 126) || (i >= 161 && i <= 172) || i >= 174;
            bytes[i] = new String(Character.toChars(printable ? i : next++));
        }
    }

    long[] encode(String text) {
        if (text.length() == 0 || text.length() > 512) throw new IllegalArgumentException("Speech text exceeds bound");
        List<Long> tokens = new ArrayList<>();
        int from = 0;
        while (from < text.length()) {
            String found = null; int index = text.length();
            for (String token : special.keySet()) {
                int at = text.indexOf(token, from);
                if (at >= 0 && (at < index || (at == index && (found == null || token.length() > found.length())))) { found = token; index = at; }
            }
            encodeOrdinary(text.substring(from, index), tokens);
            if (found == null) break;
            tokens.add((long)special.get(found)); from = index + found.length();
        }
        tokens.add(50256L); tokens.add(50256L);
        if (tokens.size() > 1024) throw new IllegalArgumentException("Speech token count exceeds bound");
        long[] result = new long[tokens.size()]; for (int i = 0; i < result.length; i++) result[i] = tokens.get(i); return result;
    }

    private void encodeOrdinary(String text, List<Long> output) {
        Matcher matcher = WORDS.matcher(text);
        while (matcher.find()) {
            byte[] utf8 = matcher.group().getBytes(StandardCharsets.UTF_8);
            List<String> pieces = new ArrayList<>(); for (byte value : utf8) pieces.add(bytes[value & 255]);
            while (pieces.size() > 1) {
                int best = Integer.MAX_VALUE, at = -1;
                for (int i = 0; i + 1 < pieces.size(); i++) {
                    Integer rank = ranks.get(pieces.get(i) + "\u0000" + pieces.get(i + 1));
                    if (rank != null && rank < best) { best = rank; at = i; }
                }
                if (at < 0) break;
                String left = pieces.get(at), right = pieces.get(at + 1);
                for (int i = 0; i + 1 < pieces.size();) {
                    if (pieces.get(i).equals(left) && pieces.get(i + 1).equals(right)) { pieces.set(i, left + right); pieces.remove(i + 1); } else i++;
                }
            }
            for (String piece : pieces) {
                Integer id = vocabulary.get(piece); if (id == null) throw new IllegalArgumentException("Unknown BPE token"); output.add((long)id);
            }
        }
    }
}
