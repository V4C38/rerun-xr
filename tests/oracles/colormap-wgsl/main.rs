use wgpu::util::DeviceExt;
fn main() { pollster::block_on(run()); }
async fn run() {
 let instance=wgpu::Instance::new(&wgpu::InstanceDescriptor{backends:wgpu::Backends::METAL,..Default::default()});
 let adapter=instance.request_adapter(&wgpu::RequestAdapterOptions::default()).await.expect("Metal adapter");
 let info=adapter.get_info();
 let (device,queue)=adapter.request_device(&wgpu::DeviceDescriptor{label:Some("Original pinned WGSL oracle"),..Default::default()},None).await.unwrap();
 let mut samples=vec![-1.0f32,-0.1,0.0,0.0031308,0.04045,0.5,1.0,1.1,2.0];
 for value in 0..=255 {samples.push(value as f32/255.0);}
 for value in 0..255 {let half=(value as f32+0.5)/255.0;samples.extend([half-0.0000001,half,half+0.0000001]);}
 let count=samples.len();
 let input=device.create_buffer_init(&wgpu::util::BufferInitDescriptor{label:Some("samples"),contents:bytemuck::cast_slice(&samples),usage:wgpu::BufferUsages::STORAGE});
 let size=(count*12*2*16) as u64;
 let output=device.create_buffer(&wgpu::BufferDescriptor{label:Some("float RGBA outputs"),size,usage:wgpu::BufferUsages::STORAGE|wgpu::BufferUsages::COPY_SRC,mapped_at_creation:false});
 let readback=device.create_buffer(&wgpu::BufferDescriptor{label:Some("oracle readback"),size,usage:wgpu::BufferUsages::COPY_DST|wgpu::BufferUsages::MAP_READ,mapped_at_creation:false});
 let shader=device.create_shader_module(wgpu::ShaderModuleDescriptor{label:Some("Pinned colormap.wgsl"),source:wgpu::ShaderSource::Wgsl(include_str!("../source.wgsl").into())});
 let pipeline=device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor{label:Some("colormap oracle"),layout:None,module:&shader,entry_point:Some("main"),compilation_options:Default::default(),cache:None});
 let bindings=device.create_bind_group(&wgpu::BindGroupDescriptor{label:None,layout:&pipeline.get_bind_group_layout(0),entries:&[wgpu::BindGroupEntry{binding:0,resource:input.as_entire_binding()},wgpu::BindGroupEntry{binding:1,resource:output.as_entire_binding()}]});
 let mut encoder=device.create_command_encoder(&Default::default());
 {let mut pass=encoder.begin_compute_pass(&Default::default());pass.set_pipeline(&pipeline);pass.set_bind_group(0,&bindings,&[]);pass.dispatch_workgroups(((count*12+63)/64) as u32,1,1);}
 encoder.copy_buffer_to_buffer(&output,0,&readback,0,size);queue.submit([encoder.finish()]);
 let (tx,rx)=std::sync::mpsc::channel();readback.slice(..).map_async(wgpu::MapMode::Read,move|r|tx.send(r).unwrap());device.poll(wgpu::Maintain::Wait);rx.recv().unwrap().unwrap();
 let data=readback.slice(..).get_mapped_range();let floats:&[f32]=bytemuck::cast_slice(&data);
 assert!(floats.iter().all(|v|v.is_finite()),"Oracle nonfinite result");
 let maps:Vec<_>=(1..=12).map(|map| {let values:Vec<_>=(0..count).map(|i| {let offset=((map-1)*count+i)*8;serde_json::json!({"srgba":&floats[offset..offset+4],"linear_rgba":&floats[offset+4..offset+8]})}).collect();serde_json::json!({"id":map,"values":values})}).collect();
 let result=serde_json::json!({"schema":1,"revision":"da3164fcb09437b5b32375460a8626cd3f960ddd","adapter":format!("{:?}",info),"input_t":samples,"maps":maps,"float_output":"Original WGSL outputs preserved; no output clamping or RGBA8 conversion"});
 std::fs::write("golden.json",serde_json::to_vec(&result).unwrap()).unwrap();
 println!("PINNED_WGSL_ORACLE_PASS maps=12 samples_per_map={} float_components={} adapter={:?}",count,floats.len(),info);
}
