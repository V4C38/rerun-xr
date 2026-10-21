//! SDK-authored temporal regression fixture, explicitly not authentic corpus evidence.
fn main() -> anyhow::Result<()> {
    use anyhow::Context as _;
    use re_sdk_types::archetypes as a;
    let output = std::path::PathBuf::from(
        std::env::args_os()
            .nth(1)
            .context("Usage: export-splat-lifecycle external.rrd")?,
    );
    let (rec, memory) =
        re_sdk::RecordingStreamBuilder::new("rerun_xr_splat_temporal_supplement").memory()?;
    rec.set_log_time_enabled(false);
    rec.set_log_tick_enabled(false);
    rec.log_static("/", &a::ViewCoordinates::RDF())?;
    rec.log_static(
        "/motion",
        &a::InstancePoses3D::new().with_translations([[0., 0., 0.], [0.5, 0., 0.]]),
    )?;
    let points = [[0., 0., 2.], [-0.2, 0.1, 2.5], [0.2, -0.1, 3.]];
    for (time, color) in [
        (0, [255, 0, 0, 128]),
        (50_000_000, [0, 255, 0, 192]),
        (75_000_000, [0, 255, 0, 192]),
        (125_000_000, [0, 255, 0, 192]),
        (150_000_000, [0, 255, 0, 192]),
        (175_000_000, [0, 255, 0, 192]),
        (200_000_000, [0, 0, 255, 128]),
        (600_000_000, [255, 255, 0, 255]),
    ] {
        rec.set_time("capture", re_log_types::TimeCell::from_duration_nanos(time));
        rec.log(
            "/motion",
            &a::GaussianSplats3D::new(points)
                .with_scales([[0.1, 0.15, 0.2]])
                .with_colors([color]),
        )?;
    }
    rec.set_time("capture", re_log_types::TimeCell::from_duration_nanos(0));
    rec.log("/motion", &a::Transform3D::from_translation([0., 0., 0.]))?;
    rec.set_time(
        "capture",
        re_log_types::TimeCell::from_duration_nanos(100_000_000),
    );
    rec.log(
        "/motion",
        &a::Transform3D::from_translation_mat3x3(
            [1., 2., 0.],
            [[-1., 0., 0.], [0.25, 1., 0.], [0., 0., 1.]],
        ),
    )?;
    rec.set_time(
        "capture",
        re_log_types::TimeCell::from_duration_nanos(400_000_000),
    );
    rec.log("/motion", &a::Clear::recursive())?;
    rec.flush_blocking()?;
    let messages = memory.take();
    let encoded = re_log_encoding::rrd::Encoder::encode(messages.iter().map(Ok))?;
    std::fs::create_dir_all(output.parent().context("Missing output parent")?)?;
    std::fs::write(&output, encoded)?;
    std::fs::write(
        output.with_extension("json"),
        serde_json::to_vec_pretty(
            &serde_json::json!({"authentic":false,"synthetic":true,"purpose":"SDK temporal lifecycle supplement; authentic million-splat evidence remains separate","cases":[{"t":0,"count":6,"sample_time":0,"rgba":[255,0,0,128],"translation":[0.,0.,0.]},{"t":100000000,"count":6,"sample_time":0,"rgba":[255,0,0,128],"translation":[1.,2.,0.]},{"t":200000000,"count":6,"sample_time":200000000,"rgba":[0,0,255,128],"translation":[1.,2.,0.]},{"t":400000000,"count":0},{"t":600000000,"count":3,"sample_time":600000000,"rgba":[255,255,0,255],"translation":[0.,0.,0.]}],"note":"Clear resets the whole pose transaction and temporal Transform; later geometry restores with identity placement."}),
        )?,
    )?;
    Ok(())
}
