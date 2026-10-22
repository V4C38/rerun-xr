//! Ordinary import-dispatch regressions; explicitly generated inputs supplement real source gates.
use super::*;

#[test]
fn dispatch_retains_local_recording_identity_and_redacts_remote_secrets() -> Result<()> {
    let directory = tempfile::tempdir()?;
    let recording = directory.path().join("test.RRD");
    std::fs::write(&recording, b"not read by the identity helper")?;
    assert!(is_local_recording(&recording));
    assert!(is_local_recording(std::path::Path::new("example.rbl")));
    assert!(!is_local_recording(std::path::Path::new(
        "https://example.test/source.rrd"
    )));
    assert!(!is_local_recording(directory.path()));
    assert!(input_origin(&recording)?.starts_with("rrd:"));
    let remote = std::path::Path::new("https://alice:secret@example.test/source.png?token=secret");
    let first = input_origin(remote)?;
    assert!(first.starts_with("url:") && !first.contains("secret") && !first.contains("alice"));
    assert_eq!(input_label(remote), "source.png");
    assert_eq!(
        input_label(std::path::Path::new(
            "https://alice:secret@example.test?token=secret"
        )),
        "Remote source"
    );
    assert_eq!(first, input_origin(remote)?);
    assert_ne!(
        first,
        input_origin(std::path::Path::new("https://example.test/source.png"))?
    );
    Ok(())
}

#[test]
fn ordinary_png_import_preserves_original_payload_and_static_source() -> Result<()> {
    use image::ImageEncoder as _;
    let directory = tempfile::tempdir()?;
    let path = directory.path().join("source.png");
    let mut bytes = vec![];
    image::codecs::png::PngEncoder::new(&mut bytes).write_image(
        &[255, 0, 0, 0, 255, 0],
        2,
        1,
        image::ExtendedColorType::Rgb8,
    )?;
    std::fs::write(&path, &bytes)?;
    let (mut hub, report) = load(path.to_str().unwrap(), Duration::from_secs(15), false)?;
    assert!(report.log_messages > 0);
    let store = hub
        .recordings()
        .find(|(id, _)| id.is_recording())
        .unwrap()
        .0
        .to_string();
    let timeline = hub.timeline_info(&store)?[0].name.clone();
    assert_eq!(timeline, crate::navigation::STATIC_TIMELINE);
    let images = hub.images_at(&store, &timeline, 0, 10, 2, &Default::default())?;
    assert_eq!(images.len(), 1);
    assert_eq!(images[0].source_resolution, [2, 1]);
    assert_eq!(images[0].source_hz, 0.);
    let tile = images[0].tile.as_ref().expect("original PNG must render");
    assert_eq!(tile.body, bytes);
    Ok(())
}

#[test]
fn malformed_import_and_zero_timeout_do_not_create_fake_source() -> Result<()> {
    let directory = tempfile::tempdir()?;
    let path = directory.path().join("bad.png");
    std::fs::write(&path, b"not a PNG")?;
    assert!(load(path.to_str().unwrap(), Duration::ZERO, false).is_err());
    match load(path.to_str().unwrap(), Duration::from_secs(5), false) {
        Err(_) => {}
        Ok((mut hub, _)) => {
            let store = hub
                .recordings()
                .find(|(id, _)| id.is_recording())
                .unwrap()
                .0
                .to_string();
            let timeline = hub.timeline_info(&store)?[0].name.clone();
            assert_eq!(timeline, crate::navigation::STATIC_TIMELINE);
            let images = hub.images_at(&store, &timeline, 0, 10, 2, &Default::default())?;
            assert!(
                !images.is_empty(),
                "Malformed source must retain a diagnostic presentation"
            );
            assert!(
                images
                    .iter()
                    .all(|image| image.tile.is_none() && image.reason.is_some())
            );
        }
    }
    Ok(())
}

#[test]
#[ignore = "Requires checksum-pinned Apache2 upstream LeRobot v2/v3 corpus materialized on external SSD"]
fn authentic_lerobot_episodes_and_generic_parquet_are_ordinary_chunks() -> Result<()> {
    let root = std::path::PathBuf::from(std::env::var("RERUN_XR_IMPORT_CORPUS")?);
    for version in ["v21_apple_storage", "v30_apple_storage"] {
        let (hub, report) = load(
            root.join(version).to_str().unwrap(),
            Duration::from_secs(60),
            false,
        )?;
        assert!(report.log_messages > 0);
        let stores = hub
            .recordings()
            .filter(|(id, _)| id.is_recording())
            .collect::<Vec<_>>();
        assert_eq!(stores.len(), 3);
        for (id, recording) in stores {
            assert!(matches!(
                id.recording_id().as_str(),
                "episode_0" | "episode_1" | "episode_2"
            ));
            let paths = recording
                .db
                .sorted_entity_paths()
                .map(|p| p.to_string())
                .collect::<Vec<_>>();
            for expected in [
                "/action",
                "/observation.state",
                "/task",
                "/observation.image",
            ] {
                assert!(
                    paths.iter().any(|p| p == expected),
                    "{version} missing {expected}: {paths:?}"
                );
            }
        }
    }
    let path = root.join("v21_apple_storage/data/chunk-000/episode_000000.parquet");
    let (hub, report) = load(path.to_str().unwrap(), Duration::from_secs(30), false)?;
    assert!(report.log_messages > 0);
    assert!(hub.inventory().to_string().contains("observation.state"));
    Ok(())
}

#[test]
fn declared_and_streamed_http_limits_reject_before_unbounded_body_admission() -> Result<()> {
    use std::io::{Read, Write};
    for declared in [true, false] {
        let listener = std::net::TcpListener::bind("127.0.0.1:0")?;
        let address = listener.local_addr()?;
        let server = std::thread::spawn(move || -> std::io::Result<()> {
            let (mut stream, _) = listener.accept()?;
            stream.set_read_timeout(Some(Duration::from_secs(5)))?;
            let mut request = [0; 4096];
            let _ = stream.read(&mut request)?;
            let header = if declared {
                "Content-Length: 8\r\n"
            } else {
                ""
            };
            write!(
                stream,
                "HTTP/1.1 200 OK\r\n{header}Connection: close\r\n\r\n12345678"
            )
        });
        let limits = SourceLimits {
            file_bytes: 4,
            input_bytes: 8,
            retained_chunk_bytes: 8,
            files: 8,
        };
        let error = load_with_limits(
            &format!("http://{address}/oversized.png"),
            Duration::from_secs(5),
            false,
            None,
            limits,
        )
        .err()
        .expect("HTTP file must be rejected");
        assert!(error.to_string().contains("byte limit"), "{error:#}");
        server.join().unwrap()?;
    }
    Ok(())
}

#[cfg(feature = "ros")]
#[test]
fn ordinary_obj_import_retains_sibling_material_resource_base() -> Result<()> {
    let directory = tempfile::tempdir()?;
    let obj = directory.path().join("part.obj");
    std::fs::write(
        directory.path().join("part.mtl"),
        "newmtl lacquer\nKd 0.2 0.4 0.6\n",
    )?;
    std::fs::write(
        &obj,
        "mtllib part.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl lacquer\nf 1 2 3\n",
    )?;
    let (mut hub, report) = load(obj.to_str().unwrap(), Duration::from_secs(10), false)?;
    assert_eq!(report.provisional_store_contexts, 1);
    let store = hub
        .catalog()
        .into_iter()
        .find(|entry| entry.recording)
        .unwrap()
        .store_id;
    let timeline = hub.timeline_info(&store)?[0].name.clone();
    let assets = hub.assets_at(&store, &timeline, 0, None, 2, 1024)?;
    assert_eq!(assets.len(), 1);
    assert_eq!(assets[0].meshes.len(), 1, "{:?}", assets[0].reason);
    assert_eq!(assets[0].meshes[0].albedo_factor, [124, 170, 203, 255]);
    assert_eq!(assets[0].meshes[0].indices.len(), 3);
    Ok(())
}
