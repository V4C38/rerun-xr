#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <stdio.h>
#include <stdatomic.h>
#include <libavcodec/avcodec.h>
#include <libavutil/imgutils.h>
#include <libswscale/swscale.h>

#define RV_MAX_PIXELS 2304000
#define RV_SLOTS 3
#if defined(__GNUC__)
#define API __attribute__((visibility("default")))
#else
#define API
#endif
struct rv_frame { int token,width,height,y_stride,uv_stride,matrix,full_range,metadata_known;int64_t pts;uint8_t *y,*uv; };
struct rv_slot {uint8_t *y,*uv;_Atomic int leased;};
struct rv_decoder {AVCodecContext *codec;AVFrame *frame;AVPacket *packet;struct SwsContext *scale;struct rv_slot slots[RV_SLOTS];int max_pixels;char error[512];};
static int fail(struct rv_decoder *decoder,int code,const char *context){char detail[256];av_strerror(code,detail,sizeof(detail));snprintf(decoder->error,sizeof(decoder->error),"%s: %s",context,detail);return -1;}
API const char *rv_video_error(struct rv_decoder *decoder){return decoder?decoder->error:"Video decoder initialization failed";}
API void rv_video_destroy(struct rv_decoder *decoder){if(!decoder)return;avcodec_free_context(&decoder->codec);av_frame_free(&decoder->frame);av_packet_free(&decoder->packet);sws_freeContext(decoder->scale);for(int i=0;i<RV_SLOTS;i++){free(decoder->slots[i].y);free(decoder->slots[i].uv);}free(decoder);}
API struct rv_decoder *rv_video_create(int codec_id,int width,int height,int max_pixels,const uint8_t *csd,int csd_length,int timebase_den){
    enum AVCodecID id=codec_id==0?AV_CODEC_ID_H264:codec_id==1?AV_CODEC_ID_HEVC:codec_id==2?AV_CODEC_ID_AV1:codec_id==3?AV_CODEC_ID_VP8:codec_id==4?AV_CODEC_ID_VP9:AV_CODEC_ID_NONE;
    if(width<1||height<1||width>4096||height>4096||max_pixels<1||max_pixels>RV_MAX_PIXELS||(int64_t)width*height>max_pixels||csd_length<0||csd_length>8*1024*1024)return NULL;
    const AVCodec *codec=codec_id==2?avcodec_find_decoder_by_name("libdav1d"):NULL;if(!codec)codec=avcodec_find_decoder(id);if(!codec)return NULL;
    struct rv_decoder *decoder=calloc(1,sizeof(*decoder));if(!decoder)return NULL;decoder->max_pixels=max_pixels;decoder->codec=avcodec_alloc_context3(codec);decoder->frame=av_frame_alloc();decoder->packet=av_packet_alloc();
    if(!decoder->codec||!decoder->frame||!decoder->packet){rv_video_destroy(decoder);return NULL;}
    decoder->codec->width=width;decoder->codec->height=height;decoder->codec->thread_count=2;decoder->codec->pkt_timebase=(AVRational){1,timebase_den>0?timebase_den:1};
    if(csd_length){decoder->codec->extradata=av_mallocz(csd_length+AV_INPUT_BUFFER_PADDING_SIZE);if(!decoder->codec->extradata){rv_video_destroy(decoder);return NULL;}memcpy(decoder->codec->extradata,csd,csd_length);decoder->codec->extradata_size=csd_length;}
    if(avcodec_open2(decoder->codec,codec,NULL)<0){rv_video_destroy(decoder);return NULL;}
    for(int i=0;i<RV_SLOTS;i++){decoder->slots[i].y=malloc(max_pixels);decoder->slots[i].uv=malloc(max_pixels/2+4096);if(!decoder->slots[i].y||!decoder->slots[i].uv){rv_video_destroy(decoder);return NULL;}}
    return decoder;
}
// 0 accepted, 1 backpressure, -1 error. Original packet PTS is never rescaled or synthesized.
API int rv_video_send(struct rv_decoder *decoder,const uint8_t *bytes,int length,int64_t pts,int keyframe){
    if(!decoder||length<0||length>8*1024*1024)return -1;int result;
    if(!bytes||length==0)result=avcodec_send_packet(decoder->codec,NULL);
    else {av_packet_unref(decoder->packet);result=av_new_packet(decoder->packet,length);if(result<0)return fail(decoder,result,"Packet allocation");memcpy(decoder->packet->data,bytes,length);decoder->packet->pts=pts;decoder->packet->dts=AV_NOPTS_VALUE;decoder->packet->flags=keyframe?AV_PKT_FLAG_KEY:0;result=avcodec_send_packet(decoder->codec,decoder->packet);av_packet_unref(decoder->packet);}
    if(result==AVERROR(EAGAIN))return 1;if(result<0&&result!=AVERROR_EOF)return fail(decoder,result,"Video sample decode");return 0;
}
// 1 leased output, 0 needs more input/free slot, 2 drained, -1 error.
API int rv_video_receive(struct rv_decoder *decoder,struct rv_frame *output){
    if(!decoder||!output)return -1;int slot=-1;for(int i=0;i<RV_SLOTS;i++)if(!atomic_load(&decoder->slots[i].leased)){slot=i;break;}if(slot<0)return 0;
    int result=avcodec_receive_frame(decoder->codec,decoder->frame);if(result==AVERROR(EAGAIN))return 0;if(result==AVERROR_EOF)return 2;if(result<0)return fail(decoder,result,"Video frame decode");
    AVFrame *frame=decoder->frame;if(frame->pts==AV_NOPTS_VALUE){snprintf(decoder->error,sizeof(decoder->error),"Decoder output has no original source PTS");av_frame_unref(frame);return -1;}
    result=av_frame_apply_cropping(frame,AV_FRAME_CROP_UNALIGNED);if(result<0){av_frame_unref(frame);return fail(decoder,result,"Video crop");}
    int width=frame->width,height=frame->height;if(width<1||height<1||width>4096||height>4096||(int64_t)width*height>decoder->max_pixels){snprintf(decoder->error,sizeof(decoder->error),"Decoded frame exceeds negotiated pixel budget");av_frame_unref(frame);return -1;}
    int matrix=frame->colorspace==AVCOL_SPC_BT709?2:(frame->colorspace==AVCOL_SPC_BT470BG||frame->colorspace==AVCOL_SPC_SMPTE170M)?1:0;
    if(frame->colorspace==AVCOL_SPC_BT2020_NCL||frame->colorspace==AVCOL_SPC_BT2020_CL){snprintf(decoder->error,sizeof(decoder->error),"BT.2020/HDR video needs server conversion");av_frame_unref(frame);return -1;}
    int full=frame->color_range==AVCOL_RANGE_JPEG?1:frame->color_range==AVCOL_RANGE_MPEG?0:-1;
    int cw=(width+1)/2,ch=(height+1)/2,uv_stride=cw*2;
    struct rv_slot *destination=&decoder->slots[slot];
    if(frame->format==AV_PIX_FMT_YUV420P||frame->format==AV_PIX_FMT_YUVJ420P){
        for(int y=0;y<height;y++)memcpy(destination->y+y*width,frame->data[0]+y*frame->linesize[0],width);
        for(int y=0;y<ch;y++)for(int x=0;x<cw;x++){destination->uv[y*uv_stride+x*2]=frame->data[1][y*frame->linesize[1]+x];destination->uv[y*uv_stride+x*2+1]=frame->data[2][y*frame->linesize[2]+x];}
    }else{
        decoder->scale=sws_getCachedContext(decoder->scale,width,height,frame->format,width,height,AV_PIX_FMT_NV12,SWS_BILINEAR,NULL,NULL,NULL);if(!decoder->scale){av_frame_unref(frame);return -1;}
        const int *coefficients=sws_getCoefficients((matrix!=0?matrix:1)==2?SWS_CS_ITU709:SWS_CS_ITU601);sws_setColorspaceDetails(decoder->scale,coefficients,full==1,coefficients,full==1,0,1<<16,1<<16);
        uint8_t *planes[4]={destination->y,destination->uv,NULL,NULL};int strides[4]={width,uv_stride,0,0};result=sws_scale(decoder->scale,(const uint8_t * const*)frame->data,frame->linesize,0,height,planes,strides);if(result!=height){av_frame_unref(frame);return fail(decoder,AVERROR_INVALIDDATA,"YUV conversion");}
    }
    *output=(struct rv_frame){slot,width,height,width,uv_stride,matrix,full,matrix!=0&&full>=0,frame->pts,destination->y,destination->uv};atomic_store(&destination->leased,1);av_frame_unref(frame);return 1;
}
API void rv_video_release(struct rv_decoder *decoder,int token){if(decoder&&token>=0&&token<RV_SLOTS)atomic_store(&decoder->slots[token].leased,0);}
API const char *rv_video_version(void){return av_version_info();}

API int rv_video_supported(void){int result=0;enum AVCodecID ids[]={AV_CODEC_ID_H264,AV_CODEC_ID_HEVC,AV_CODEC_ID_AV1,AV_CODEC_ID_VP8,AV_CODEC_ID_VP9};for(int i=0;i<5;i++)if(avcodec_find_decoder(ids[i]))result|=1<<i;return result;}
