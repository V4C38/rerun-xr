package io.rerun.xr.assistant;
import java.nio.file.*;
import org.json.*;

/** Executes shared English/Chinese vectors against the actual production suffix rule. */
public final class SpeechTextNormalizationCheck {
    public static void main(String[] args)throws Exception {
        JSONObject root=new JSONObject(new String(Files.readAllBytes(Paths.get(args[0])),"UTF-8"));
        if(!SpeechTextNormalization.POLICY.equals(root.getString("policy")))throw new AssertionError("policy differs");
        JSONArray vectors=root.getJSONArray("vectors");
        for(int i=0;i<vectors.length();i++){
            JSONObject row=vectors.getJSONObject(i);String actual=SpeechTextNormalization.terminal(row.getString("input"),row.getString("language"));
            if(!actual.equals(row.getString("expected")))throw new AssertionError("normalization vector "+i+": "+actual);
        }
        System.out.println("PASS\t"+vectors.length()+"\tShared English/Chinese production normalization vectors");
    }
}
