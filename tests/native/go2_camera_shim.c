/* CPU-only OpenXR ABI oracle. Used by Go2CameraVerification in the Unity Editor. */
#include <stdint.h>
#include <string.h>
#include <stddef.h>
struct quat {float x,y,z,w;};
struct vec {float x,y,z;};
struct pose {struct quat q;struct vec p;};
struct create {int32_t type;void *next;int32_t ref;struct pose pose;};
struct location {int32_t type;void *next;uint64_t flags;struct pose pose;};
struct frame {int32_t type;void *next;int64_t time,period;uint32_t render;};
static int64_t located_time;
static uint64_t flags=15;
static int destroyed;
static int create_space(uint64_t session,struct create *info,uint64_t *space){
    if(session!=10||info->type!=37||info->ref!=1||info->pose.q.w!=1)return -1;
    *space=20;return 0;
}
static int locate_space(uint64_t space,uint64_t basis,int64_t time,struct location *out){
    if(space!=20||basis!=99||out->type!=42)return -1;
    located_time=time;out->flags=flags;
    out->pose=(struct pose){{0,0,0,1},{1,2,3}};return 0;
}
static int destroy_space(uint64_t space){if(space!=20)return -1;destroyed++;return 0;}
static int wait_frame(uint64_t session,void *info,struct frame *out){(void)session;(void)info;out->time=INT64_C(987654321098765);out->period=11111111;return 0;}
int go2_shim_get_proc(uint64_t instance,const char *name,void **function){
    (void)instance;
    if(!strcmp(name,"xrCreateReferenceSpace"))*function=(void*)create_space;
    else if(!strcmp(name,"xrLocateSpace"))*function=(void*)locate_space;
    else if(!strcmp(name,"xrDestroySpace"))*function=(void*)destroy_space;
    else if(!strcmp(name,"xrWaitFrame"))*function=(void*)wait_frame;
    else{*function=NULL;return -1;}return 0;
}
int64_t go2_shim_located_time(void){return located_time;}
void go2_shim_set_flags(uint64_t value){flags=value;}
int go2_shim_destroyed(void){return destroyed;}
int go2_shim_call_get_proc(void *proc,const char *name,void **out){return ((int(*)(uint64_t,const char*,void**))proc)(1,name,out);}
int go2_shim_call_wait_frame(void *proc,void *state){return ((int(*)(uint64_t,void*,void*))proc)(10,NULL,state);}
/* PICO's public raw plugin returns this RH layout. The higher managed API
 * reflects Z and quaternion Z/W; it must not be mixed with raw VIEW poses. */
struct camera_extrinsics {int32_t type;void *next;struct pose pose;};
int go2_shim_raw_camera_extrinsic(int device,struct camera_extrinsics *out){
    if(device!=1)return -1;
    out->type=1000340013;out->next=NULL;
    out->pose=(struct pose){{.1825741858f,.3651483717f,.5477225575f,.7302967433f},{.031f,-.022f,-.047f}};
    return 0;
}
int go2_shim_unity_camera_extrinsic(int device,struct camera_extrinsics *out){
    int result=go2_shim_raw_camera_extrinsic(device,out);
    if(!result){out->pose.p.z=-out->pose.p.z;out->pose.q.z=-out->pose.q.z;out->pose.q.w=-out->pose.q.w;}
    return result;
}
