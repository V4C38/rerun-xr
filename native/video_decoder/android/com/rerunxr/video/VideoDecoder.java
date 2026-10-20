package com.rerunxr.video;

import android.graphics.ImageFormat;
import android.graphics.Rect;
import android.media.Image;
import android.media.ImageReader;
import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaCodecList;
import java.util.ArrayList;
import android.media.MediaFormat;
import android.os.Handler;
import android.os.HandlerThread;
import java.nio.ByteBuffer;
import java.util.ArrayDeque;
import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

/** Owner-thread JNI API; codec and image access are confined to one worker. */
public final class VideoDecoder implements AutoCloseable {
    public static final int INPUT_BYTES = 8 * 1024 * 1024, INPUT_COUNT = 32, OUTPUT_COUNT = 3;
    public static final int HARD_MAX_PIXELS = 2304000;
    public static String[] supportedCodecs(int width,int height) {
        ArrayList<String> result=new ArrayList<>();String[] names={"h264","h265","av1","vp8","vp9"};String[] mimes={"video/avc","video/hevc","video/av01","video/x-vnd.on2.vp8","video/x-vnd.on2.vp9"};
        for(int i=0;i<names.length;i++)for(MediaCodecInfo info:new MediaCodecList(MediaCodecList.REGULAR_CODECS).getCodecInfos()) {
            if(info.isEncoder()||!info.isHardwareAccelerated())continue;
            try{MediaCodecInfo.VideoCapabilities capabilities=info.getCapabilitiesForType(mimes[i]).getVideoCapabilities();if(capabilities!=null&&capabilities.isSizeSupported(width,height)){result.add(names[i]);break;}}catch(IllegalArgumentException ignored){}
        }
        return result.toArray(new String[0]);
    }

    private static final class Packet { byte[] data; long id, sourcePts, codecUs; boolean keyframe; }
    private static final class Stamp { long sourcePts; Stamp(long value) { sourcePts=value; } }
    private static final class Slot {
        ByteBuffer y, uv; int width,height,uvStride,matrix; boolean full,known,leased,ready; long pts;
    }
    private static final ArrayDeque<Slot> pool=new ArrayDeque<>();
    private static int allocatedSlots;
    private static synchronized Slot[] reserveSlots() {
        if(pool.size()+6-allocatedSlots<OUTPUT_COUNT)throw new IllegalStateException("Bounded native video pool exhausted");
        Slot[] result=new Slot[OUTPUT_COUNT];
        for(int i=0;i<result.length;i++){Slot slot=pool.poll();if(slot==null){slot=new Slot();slot.y=ByteBuffer.allocateDirect(HARD_MAX_PIXELS);slot.uv=ByteBuffer.allocateDirect(HARD_MAX_PIXELS/2+4096);allocatedSlots++;}result[i]=slot;}
        return result;
    }
    private static synchronized void returnSlots(Slot[] values){for(Slot slot:values){slot.ready=false;slot.leased=false;pool.add(slot);}}
    private final Object gate = new Object();
    private final ArrayDeque<Packet> inputs = new ArrayDeque<>();
    private final ArrayDeque<Long> consumed = new ArrayDeque<>();
    private final ArrayDeque<Integer> ready = new ArrayDeque<>();
    private final Map<Long,ArrayDeque<Stamp>> stamps = new HashMap<>();
    private final Map<Long,ArrayDeque<Stamp>> rendered = new HashMap<>();
    private final Slot[] slots;
    private HandlerThread thread; private Handler handler; private MediaCodec codec; private ImageReader reader;
    private int inputBytes,pendingStamps,maxPixels,matrixHint; private Boolean rangeHint;
    private volatile boolean drained;private volatile int pendingRendered;
    private volatile String error=""; private volatile boolean closed; private boolean ending,eosQueued;
    private int outputMatrix; private Boolean outputRange;
    private final MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();

    public VideoDecoder(int codecId,int width,int height,int pixelLimit,byte[] csd0,byte[] csd1,int matrix,int range) {
        if(width<1||height<1||width>4096||height>4096||pixelLimit<1||pixelLimit>HARD_MAX_PIXELS||(long)width*height>pixelLimit)throw new IllegalArgumentException("Video dimensions exceed negotiated decoder budget");
        maxPixels=pixelLimit;matrixHint=matrix;rangeHint=range<0?null:range!=0;
        slots=reserveSlots();
        thread=new HandlerThread("RerunXR MediaCodec");thread.start();handler=new Handler(thread.getLooper());
        CountDownLatch started=new CountDownLatch(1);
        handler.post(()->{
            try {
                String mime=codecId==0?"video/avc":codecId==1?"video/hevc":codecId==2?"video/av01":codecId==3?"video/x-vnd.on2.vp8":codecId==4?"video/x-vnd.on2.vp9":null;
                if(mime==null)throw new IllegalArgumentException("Unsupported video codec");
                reader=ImageReader.newInstance(width,height,ImageFormat.YUV_420_888,OUTPUT_COUNT);
                reader.setOnImageAvailableListener(value->drainImages(),handler);
                MediaFormat format=MediaFormat.createVideoFormat(mime,width,height);
                format.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE,INPUT_BYTES);
                if(csd0!=null&&csd0.length>0)format.setByteBuffer("csd-0",ByteBuffer.wrap(csd0));
                if(csd1!=null&&csd1.length>0)format.setByteBuffer("csd-1",ByteBuffer.wrap(csd1));
                codec=MediaCodec.createDecoderByType(mime);codec.configure(format,reader.getSurface(),null,0);codec.start();handler.post(pump);
            }catch(Exception failure){fail(failure);}finally{started.countDown();}
        });
        try{if(!started.await(5,TimeUnit.SECONDS)){close();throw new IllegalStateException("MediaCodec initialization timed out");}}catch(InterruptedException failure){Thread.currentThread().interrupt();throw new IllegalStateException(failure);}
        if(!error.isEmpty()){close();throw new IllegalStateException(error);}
    }
    public boolean enqueue(long sampleId,long sourcePts,long codecUs,boolean keyframe,byte[] bytes) {
        if(bytes==null||bytes.length==0||bytes.length>INPUT_BYTES)return false;
        synchronized(gate){if(closed||!error.isEmpty()||ending||inputs.size()>=INPUT_COUNT||inputBytes+bytes.length>INPUT_BYTES)return false;
            Packet packet=new Packet();packet.id=sampleId;packet.sourcePts=sourcePts;packet.codecUs=codecUs;packet.keyframe=keyframe;packet.data=bytes;
            inputs.add(packet);inputBytes+=bytes.length;return true;}
    }
    public void end(){synchronized(gate){ending=true;}}
    public String error(){return error;}
    public boolean drained(){synchronized(gate){if(!drained||pendingRendered!=0||!ready.isEmpty())return false;for(Slot slot:slots)if(slot.leased)return false;return true;}}
    public int queuedBytes(){synchronized(gate){return inputBytes;}}
    public long[] consumed(){synchronized(gate){long[] result=new long[consumed.size()];for(int i=0;i<result.length;i++)result[i]=consumed.remove();return result;}}
    public int acquire(){synchronized(gate){if(ready.isEmpty())return -1;int index=ready.remove();Slot slot=slots[index];slot.ready=false;slot.leased=true;return index;}}
    public ByteBuffer y(int index){return slots[index].y;}
    public ByteBuffer uv(int index){return slots[index].uv;}
    public long pts(int index){return slots[index].pts;}
    public int width(int index){return slots[index].width;}
    public int height(int index){return slots[index].height;}
    public int uvStride(int index){return slots[index].uvStride;}
    public int matrix(int index){return slots[index].matrix;}
    public boolean fullRange(int index){return slots[index].full;}
    public boolean metadataKnown(int index){return slots[index].known;}
    public void release(int index){synchronized(gate){if(index<0||index>=slots.length||!slots[index].leased)throw new IllegalStateException("Invalid video frame lease");slots[index].leased=false;}}
    private final Runnable pump=new Runnable(){public void run(){
        if(closed||codec==null||!error.isEmpty())return;
        try {
            for(int count=0;count<4;count++) {
                Packet packet;boolean eos;
                synchronized(gate){packet=inputs.peek();eos=packet==null&&ending&&!eosQueued;if(consumed.size()>=INPUT_COUNT||pendingStamps>=128)break;}
                if(packet==null&&!eos)break;
                int index=codec.dequeueInputBuffer(0);if(index<0)break;
                if(eos){codec.queueInputBuffer(index,0,0,0,MediaCodec.BUFFER_FLAG_END_OF_STREAM);eosQueued=true;break;}
                ByteBuffer destination=codec.getInputBuffer(index);if(destination==null||destination.capacity()<packet.data.length)throw new IllegalStateException("Decoder input buffer cannot hold source sample");
                destination.clear();destination.put(packet.data);stamps.computeIfAbsent(packet.codecUs,key->new ArrayDeque<>()).add(new Stamp(packet.sourcePts));pendingStamps++;
                codec.queueInputBuffer(index,0,packet.data.length,packet.codecUs,packet.keyframe?MediaCodec.BUFFER_FLAG_KEY_FRAME:0);
                synchronized(gate){inputs.remove();inputBytes-=packet.data.length;consumed.add(packet.id);}
            }
            for(int count=0;count<4;count++) {
                int index=codec.dequeueOutputBuffer(info,0);
                if(index==MediaCodec.INFO_OUTPUT_FORMAT_CHANGED){readFormat(codec.getOutputFormat());continue;}
                if(index<0)break;
                ArrayDeque<Stamp> values=stamps.get(info.presentationTimeUs);
                if(values!=null&&!values.isEmpty()) {
                    Stamp stamp=values.remove();if(values.isEmpty())stamps.remove(info.presentationTimeUs);pendingStamps--;
                    rendered.computeIfAbsent(info.presentationTimeUs*1000L,key->new ArrayDeque<>()).add(stamp);pendingRendered++;codec.releaseOutputBuffer(index,true);
                }else if((info.flags&(MediaCodec.BUFFER_FLAG_END_OF_STREAM|MediaCodec.BUFFER_FLAG_CODEC_CONFIG))!=0)codec.releaseOutputBuffer(index,false);
                else throw new IllegalStateException("Decoder output lost original source PTS");
                if((info.flags&MediaCodec.BUFFER_FLAG_END_OF_STREAM)!=0)drained=true;
            }
            drainImages();
        }catch(Exception failure){fail(failure);}
        if(!closed&&!error.isEmpty())return;if(!closed)handler.postDelayed(this,2);
    }};
    private void readFormat(MediaFormat format) {
        if(format.containsKey(MediaFormat.KEY_COLOR_STANDARD)){int standard=format.getInteger(MediaFormat.KEY_COLOR_STANDARD);outputMatrix=standard==MediaFormat.COLOR_STANDARD_BT709?2:(standard==MediaFormat.COLOR_STANDARD_BT601_NTSC||standard==MediaFormat.COLOR_STANDARD_BT601_PAL)?1:0;if(outputMatrix==0&&standard!=0)throw new IllegalStateException("Unsupported decoder color standard: "+standard);}
        if(format.containsKey(MediaFormat.KEY_COLOR_RANGE)){int range=format.getInteger(MediaFormat.KEY_COLOR_RANGE);if(range!=MediaFormat.COLOR_RANGE_FULL&&range!=MediaFormat.COLOR_RANGE_LIMITED)throw new IllegalStateException("Unsupported decoder color range: "+range);outputRange=range==MediaFormat.COLOR_RANGE_FULL;}
    }
    private void drainImages() {
        if(reader==null||closed)return;
        while(true) {
            int free=-1;synchronized(gate){for(int i=0;i<slots.length;i++)if(!slots[i].ready&&!slots[i].leased){free=i;break;}}
            if(free<0)return;
            Image image=reader.acquireNextImage();if(image==null)return;
            try {
                if(image.getFormat()!=ImageFormat.YUV_420_888)throw new IllegalStateException("Unsupported decoder output format: "+image.getFormat());
                ArrayDeque<Stamp> values=rendered.get(image.getTimestamp());if(values==null||values.isEmpty())throw new IllegalStateException("ImageReader timestamp has no original source PTS");Stamp stamp=values.remove();if(values.isEmpty())rendered.remove(image.getTimestamp());pendingRendered--;
                Rect crop=image.getCropRect();int width=crop.width(),height=crop.height();if(width<1||height<1||(long)width*height>maxPixels)throw new IllegalStateException("Decoder crop exceeds negotiated pixel budget");
                Slot slot=slots[free];int chromaWidth=(width+1)/2,chromaHeight=(height+1)/2;int uvStride=chromaWidth*2;
                Image.Plane[] planes=image.getPlanes();if(planes.length!=3)throw new IllegalStateException("YUV decoder did not expose three planes");
                copyPlane(planes[0],crop.left,crop.top,width,height,slot.y);
                YuvPlanes.interleave(planes[1].getBuffer(),planes[1].getRowStride(),planes[1].getPixelStride(),planes[2].getBuffer(),planes[2].getRowStride(),planes[2].getPixelStride(),crop.left/2,crop.top/2,chromaWidth,chromaHeight,slot.uv);
                slot.width=width;slot.height=height;slot.uvStride=uvStride;slot.pts=stamp.sourcePts;slot.matrix=outputMatrix!=0?outputMatrix:matrixHint!=0?matrixHint:1;slot.full=outputRange!=null?outputRange:rangeHint!=null?rangeHint:false;slot.known=(outputMatrix!=0||matrixHint!=0)&&(outputRange!=null||rangeHint!=null);
                synchronized(gate){slot.ready=true;ready.add(free);}
            }catch(Exception failure){fail(failure);return;}finally{image.close();}
        }
    }
    private static void copyPlane(Image.Plane plane,int left,int top,int width,int height,ByteBuffer output) {
        YuvPlanes.copy(plane.getBuffer(),plane.getRowStride(),plane.getPixelStride(),left,top,width,height,output);
    }
    private void fail(Exception failure){error=failure.getClass().getSimpleName()+": "+failure.getMessage();}
    public void close() {
        if(closed)return;closed=true;CountDownLatch stopped=new CountDownLatch(1);
        if(handler!=null)handler.post(()->{try{if(codec!=null){codec.stop();codec.release();codec=null;}}catch(Exception ignored){}finally{if(reader!=null){reader.close();reader=null;}synchronized(gate){inputs.clear();ready.clear();consumed.clear();inputBytes=0;stamps.clear();rendered.clear();}returnSlots(slots);thread.quitSafely();stopped.countDown();}});
        try{if(!stopped.await(2,TimeUnit.SECONDS))error="MediaCodec shutdown timed out; bounded pool remains reserved";}catch(InterruptedException failure){Thread.currentThread().interrupt();}
    }
}
