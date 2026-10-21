struct Case {origin:vec4f,direction:vec4f,style:vec4f,attributes:vec4u};
@group(0) @binding(0) var<storage,read> cases:array<Case>;
@group(0) @binding(1) var<storage,read_write> outputs:array<vec4f>;
@compute @workgroup_size(64) fn main(@builtin(global_invocation_id) id:vec3u){
if(id.x>=arrayLength(&cases)){return;}
let c=cases[id.x];volume.value_range=c.style.xy;volume.gamma=c.style.z;volume.optical_density=c.style.w;volume.colormap=c.attributes.x;
let result=raymarch(Ray(c.origin.xyz,normalize(c.direction.xyz)),vec2i(c.attributes.yz),c.origin.w);
outputs[id.x*2u]=result.color;outputs[id.x*2u+1u]=vec4f(result.hit_position,1);
}
