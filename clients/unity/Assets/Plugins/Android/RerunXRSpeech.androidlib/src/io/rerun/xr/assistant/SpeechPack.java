package io.rerun.xr.assistant;

import java.io.BufferedReader;
import java.io.File;
import java.io.FileInputStream;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.security.MessageDigest;
import java.util.HashSet;
import java.util.Locale;
import java.util.Set;
import org.json.JSONArray;
import org.json.JSONObject;

/** Bounded, manifest-pinned assets. Paths can only resolve to inventoried files. */
final class SpeechPack {
    final File root;
    final JSONObject config;
    final Set<String> files = new HashSet<>();
    final Set<String> pronunciations = new HashSet<>();
    SpeechPack(File directory, String expectedHash) throws Exception {
        root = directory.getCanonicalFile();
        File manifest = new File(root, "manifest.json");
        if (!expectedHash.matches("[0-9a-f]{64}") || !manifest.isFile() || manifest.length() > 1024 * 1024 || !hash(manifest).equals(expectedHash)) throw new IllegalArgumentException("Speech manifest checksum is missing or invalid");
        config = new JSONObject(new String(Files.readAllBytes(manifest.toPath()), StandardCharsets.UTF_8));
        if (!"rerun-xr-speech-pack/1".equals(config.getString("format")) || !"2.0.1".equals(config.getString("runtime_version"))) throw new IllegalArgumentException("Unsupported speech pack/runtime version");
        JSONArray inventory = config.getJSONArray("files"); long total = 0;
        if (inventory.length() == 0 || inventory.length() > 1024) throw new IllegalArgumentException("Speech file inventory exceeds bound");
        for (int i = 0; i < inventory.length(); i++) {
            JSONObject entry = inventory.getJSONObject(i); String relative = entry.getString("path");
            File file = checkedPath(relative); long length = entry.getLong("bytes");
            if (!files.add(relative) || length <= 0 || length > 512L * 1024 * 1024 || !file.isFile() || file.length() != length || !hash(file).equals(entry.getString("sha256"))) throw new IllegalArgumentException("Speech file identity mismatch: " + relative);
            total += length; if (total > 1024L * 1024 * 1024) throw new IllegalArgumentException("Speech pack exceeds 1 GiB");
        }
        JSONArray lexicons = config.getJSONObject("tts").getJSONArray("lexicons");
        for (int i = 0; i < lexicons.length(); i++) {
            File file = new File(path(lexicons.getString(i)));
            if (file.length() > 64L * 1024 * 1024) throw new IllegalArgumentException("Pronunciation lexicon exceeds bound");
            try (BufferedReader reader = new BufferedReader(new InputStreamReader(new FileInputStream(file), StandardCharsets.UTF_8))) {
                String line;
                while ((line = reader.readLine()) != null) {
                    int at = line.indexOf(' '); if (at < 0) at = line.indexOf('\t');
                    if (at > 0) pronunciations.add(line.substring(0, at).toLowerCase(Locale.ROOT));
                    if (pronunciations.size() > 2000000) throw new IllegalArgumentException("Pronunciation count exceeds bound");
                }
            }
        }
    }
    String path(String relative) throws Exception {
        if (!files.contains(relative)) throw new IllegalArgumentException("Uninventoried speech asset");
        return checkedPath(relative).getPath();
    }
    String paths(JSONArray entries) throws Exception {
        StringBuilder result = new StringBuilder();
        for (int i = 0; i < entries.length(); i++) { if (i > 0) result.append(','); result.append(path(entries.getString(i))); }
        return result.toString();
    }
    private File checkedPath(String relative) throws Exception {
        if (relative.length() == 0 || relative.length() > 512 || relative.startsWith("/") || relative.contains("\\") || relative.contains(":")) throw new IllegalArgumentException("Unsafe speech asset path");
        for (String part : relative.split("/", -1)) if (part.isEmpty() || part.equals(".") || part.equals("..")) throw new IllegalArgumentException("Unsafe speech asset segment");
        File result = new File(root, relative).getCanonicalFile();
        if (!result.toPath().startsWith(root.toPath())) throw new IllegalArgumentException("Speech asset escapes root");
        return result;
    }
    void requirePronunciations(String text) {
        // Current sherpa Kokoro silently skips unknown lexicon words. Reject instead.
        for (String word : text.toLowerCase(Locale.ROOT).split("[^\\p{L}']+")) {
            if (word.isEmpty() || pronunciations.contains(word)) continue;
            boolean chinese = word.codePoints().allMatch(c -> Character.UnicodeScript.of(c) == Character.UnicodeScript.HAN);
            if (chinese && word.codePoints().allMatch(c -> pronunciations.contains(new String(Character.toChars(c))))) continue;
            throw new IllegalArgumentException("Local pronunciation unavailable: " + word);
        }
    }
    static String hash(File file) throws Exception {
        MessageDigest digest = MessageDigest.getInstance("SHA-256"); byte[] block = new byte[65536];
        try (FileInputStream stream = new FileInputStream(file)) { int count; while ((count = stream.read(block)) != -1) digest.update(block, 0, count); }
        StringBuilder result = new StringBuilder(); for (byte value : digest.digest()) result.append(String.format(Locale.ROOT, "%02x", value & 255)); return result.toString();
    }
}
