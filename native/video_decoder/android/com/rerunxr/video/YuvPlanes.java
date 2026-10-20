package com.rerunxr.video;
import java.nio.ByteBuffer;
/** Android-independent stride/crop conversion, exercised by the desktop JVM checks. */
public final class YuvPlanes {
    private YuvPlanes(){}
    public static void copy(ByteBuffer input,int rowStride,int pixelStride,int left,int top,int width,int height,ByteBuffer output) {
        if(rowStride<1||pixelStride<1||left<0||top<0||width<1||height<1||(long)width*height>output.capacity())throw new IllegalArgumentException("Invalid YUV plane dimensions");
        int origin=input.position();long last=(long)origin+(top+height-1L)*rowStride+(left+width-1L)*pixelStride;
        if(last>=input.limit())throw new IllegalArgumentException("YUV crop exceeds source plane");
        output.clear();for(int y=0;y<height;y++)for(int x=0;x<width;x++)output.put(input.get(origin+(top+y)*rowStride+(left+x)*pixelStride));output.flip();
    }
    public static void interleave(ByteBuffer u,int uRows,int uPixels,ByteBuffer v,int vRows,int vPixels,int left,int top,int width,int height,ByteBuffer output) {
        if(uRows<1||vRows<1||uPixels<1||vPixels<1||left<0||top<0||width<1||height<1||(long)width*height*2>output.capacity())throw new IllegalArgumentException("Invalid UV plane dimensions");
        int ub=u.position(),vb=v.position();long ul=(long)ub+(top+height-1L)*uRows+(left+width-1L)*uPixels,vl=(long)vb+(top+height-1L)*vRows+(left+width-1L)*vPixels;
        if(ul>=u.limit()||vl>=v.limit())throw new IllegalArgumentException("UV crop exceeds source planes");
        output.clear();for(int y=0;y<height;y++)for(int x=0;x<width;x++){output.put(u.get(ub+(top+y)*uRows+(left+x)*uPixels));output.put(v.get(vb+(top+y)*vRows+(left+x)*vPixels));}output.flip();
    }
}
