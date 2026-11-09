package io.rerun.xr.assistant;

/** Versioned synthesis-only punctuation. Never changes captions or spoken words. */
final class SpeechTextNormalization {
    static final String POLICY = "rerun-xr-english-terminal-period/1";
    private static String trimEnd(String text) {
        int end=text.length();while(end>0&&" \t\r\n".indexOf(text.charAt(end-1))>=0)end--;
        return text.substring(0,end);
    }
    static String terminal(String text,String language) {
        if(text==null||!"en".equals(language))return text;
        String core=trimEnd(text);
        while(!core.isEmpty()&&(core.endsWith(".")||core.endsWith("\u2026")))core=trimEnd(core.substring(0,core.length()-1));
        if(core.isEmpty()||core.endsWith("?")||core.endsWith("!"))return core;
        return core+".";
    }
}
