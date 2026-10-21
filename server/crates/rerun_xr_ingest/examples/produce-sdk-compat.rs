//! Actual pinned SDK producer for file/gRPC compatibility, explicitly synthetic.
use anyhow::{Context as _, Result, ensure};
use re_sdk_types::archetypes as a;
use sha2::{Digest as _, Sha256};
fn main() -> Result<()> {
    let args = std::env::args().skip(1).collect::<Vec<_>>();
    ensure!(
        args.len() == 3,
        "Usage: produce-sdk-compat file|grpc DEST REFERENCE.json"
    );
    let file = args[0] == "file";
    ensure!(file || args[0] == "grpc", "Unknown sink");
    let builder = re_sdk::RecordingStreamBuilder::new("rerun-xr-sdk-compat");
    let (rec, storage) = if file {
        let (rec, storage) = builder.memory()?;
        (rec, Some(storage))
    } else {
        (builder.connect_grpc_opts(&args[1])?, None)
    };
    let info = rec
        .store_info()
        .context("Missing native producer identity")?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::RFU())?;
    rec.log_static(
        "/reference",
        &a::Points3D::new([[0., 0., 0.]])
            .with_colors([[255, 255, 255]])
            .with_radii([0.01]),
    )?;
    let base = 9_007_199_254_741_001_i64;
    let mut rows = Vec::new();
    for frame in 0..=3_i64 {
        let t = base + frame * 30;
        rec.set_time_sequence("compat_tick", t);
        if frame == 2 {
            rec.log("/compat", &a::Clear::recursive())?;
            rows.push(serde_json::json!({"t":t,"cleared":true}));
            continue;
        }
        let f = frame as f32;
        let points = [[f, 1., 2.], [f + 0.5, -1., 3.]];
        let colors = [[255_u8, 0, 0], [0, 255, 0]];
        let pixels = [
            [[255_u8, 0, frame as u8], [0, 255, frame as u8]],
            [[0, 0, 255], [255, 255, 255]],
        ];
        rec.log("/compat", &a::Transform3D::from_translation([10., 0., 0.]))?;
        rec.log(
            "/compat/points",
            &a::Points3D::new(points)
                .with_colors(colors)
                .with_radii([0.01]),
        )?;
        rec.log(
            "/compat/image",
            &a::Image::from_rgb24(
                pixels.into_iter().flatten().flatten().collect::<Vec<_>>(),
                [2, 2],
            ),
        )?;
        let document = format!("SDK compatibility frame {frame}");
        rec.log("/compat/document", &a::TextDocument::new(document.clone()))?;
        let scalar = f * 2. + 0.5;
        rec.log("/compat/scalar", &a::Scalars::new([scalar as f64]))?;
        rows.push(serde_json::json!({"t":t,"points":points,"colors":colors,"pixels":pixels,"document":document,"scalar":scalar}));
    }
    rec.flush_blocking()?;
    let mut reference = serde_json::json!({"synthetic":true,"sdk_version":re_sdk::build_info().version.to_string(),"sdk_store_id":info.store_id.to_string(),"application_id":"rerun-xr-sdk-compat","mode":args[0],"timeline":"compat_tick","source_transform":[10,0,0],"rows":rows,"seek_order":[base,base+30,base+60,base+90,base+30,base+60,base]});
    if let Some(storage) = storage {
        let path = std::path::Path::new(&args[1]);
        ensure!(!path.exists(), "Preserve prior evidence");
        std::fs::create_dir_all(path.parent().context("Missing parent directory")?)?;
        let messages = storage.take();
        let bytes = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
        std::fs::write(path, &bytes)?;
        reference["recording"] = args[1].clone().into();
        reference["sha256"] = format!("{:x}", Sha256::digest(&bytes)).into();
    }
    drop(rec);
    let output = std::path::Path::new(&args[2]);
    std::fs::create_dir_all(output.parent().context("Missing reference parent")?)?;
    std::fs::write(output, serde_json::to_vec_pretty(&reference)?)?;
    println!("{reference}");
    Ok(())
}
