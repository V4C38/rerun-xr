use super::*;
use axum::{
    Router,
    extract::State,
    http::{HeaderMap, StatusCode},
    response::IntoResponse,
    routing::get,
};
use std::sync::atomic::{AtomicU64, Ordering};
#[derive(Clone)]
struct Fixture {
    requests: Arc<AtomicUsize>,
    bodies: Arc<[u8]>,
    fail: bool,
    delay: Duration,
    headers: Arc<Mutex<Vec<HeaderMap>>>,
}
fn png() -> Vec<u8> {
    let image = image::RgbaImage::from_pixel(4, 4, image::Rgba([20, 80, 160, 255]));
    let mut bytes = std::io::Cursor::new(Vec::new());
    image.write_to(&mut bytes, image::ImageFormat::Png).unwrap();
    bytes.into_inner()
}
async fn fixture(
    fail: bool,
    delay: Duration,
) -> Result<(String, Fixture, tokio::task::JoinHandle<()>)> {
    let state = Fixture {
        requests: Arc::new(AtomicUsize::new(0)),
        bodies: png().into(),
        fail,
        delay,
        headers: Arc::new(Mutex::new(Vec::new())),
    };
    async fn tile(State(state): State<Fixture>, headers: HeaderMap) -> impl IntoResponse {
        state.requests.fetch_add(1, Ordering::Relaxed);
        state.headers.lock().unwrap().push(headers.clone());
        tokio::time::sleep(state.delay).await;
        if state.fail {
            return (StatusCode::FORBIDDEN, HeaderMap::new(), Vec::new());
        }
        let mut output = HeaderMap::new();
        output.insert(reqwest::header::ETAG, "\"v1\"".parse().unwrap());
        if headers
            .get(reqwest::header::IF_NONE_MATCH)
            .is_some_and(|v| v == "\"v1\"")
        {
            output.insert(
                reqwest::header::CACHE_CONTROL,
                "max-age=604800".parse().unwrap(),
            );
            (StatusCode::NOT_MODIFIED, output, Vec::new())
        } else {
            output.insert(reqwest::header::CACHE_CONTROL, "max-age=0".parse().unwrap());
            (StatusCode::OK, output, state.bodies.to_vec())
        }
    }
    let app = Router::new()
        .route("/{z}/{x}/{file}", get(tile))
        .with_state(state.clone());
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await?;
    let address = listener.local_addr()?;
    let task = tokio::spawn(async move {
        axum::serve(listener, app).await.unwrap();
    });
    Ok((
        format!("http://{address}/{{z}}/{{x}}/{{y}}.png"),
        state,
        task,
    ))
}
fn config(root: &Path, template: Option<String>) -> Config {
    Config {
        cache: root.join("cache"),
        offline: None,
        network: true,
        mapbox_token: None,
        user_agent: "RerunXR/0.1 regression local-only".into(),
        reserve: Arc::new(|_| Ok(Arc::new(()))),
        osm_template: template,
    }
}
#[tokio::test]
async fn local_http_cache_uses_identification_conditional_revalidation_restart_and_corruption()
-> Result<()> {
    let root = tempfile::tempdir()?;
    let (template, state, server) = fixture(false, Duration::ZERO).await?;
    let fetcher = GeoTileFetcher::new(config(root.path(), Some(template.clone())))?;
    let cancel = CancellationToken::new();
    let key = TileKey { z: 1, x: 1, y: 0 };
    let first = fetcher.fetch(Provider::OpenStreetMap, key, &cancel).await?;
    assert_eq!(&*first.bytes, &*state.bodies);
    assert_eq!((first.width, first.height, first.format), (4, 4, 2));
    let second = fetcher.fetch(Provider::OpenStreetMap, key, &cancel).await?;
    assert_eq!(&*second.bytes, &*first.bytes);
    assert_eq!(state.requests.load(Ordering::Relaxed), 2);
    let _ = fetcher.fetch(Provider::OpenStreetMap, key, &cancel).await?;
    assert_eq!(state.requests.load(Ordering::Relaxed), 2);
    {
        let headers = state.headers.lock().unwrap();
        assert_eq!(
            headers[0][reqwest::header::USER_AGENT],
            "RerunXR/0.1 regression local-only"
        );
        assert!(!headers[0].contains_key(reqwest::header::CACHE_CONTROL));
        assert_eq!(headers[1][reqwest::header::IF_NONE_MATCH], "\"v1\"");
    }
    drop(fetcher);
    let restarted = GeoTileFetcher::new(config(root.path(), Some(template.clone())))?;
    assert_eq!(
        &*restarted
            .fetch(Provider::OpenStreetMap, key, &cancel)
            .await?
            .bytes,
        &*state.bodies
    );
    assert_eq!(state.requests.load(Ordering::Relaxed), 2);
    drop(restarted);
    let body = std::fs::read_dir(root.path().join("cache"))?
        .filter_map(Result::ok)
        .map(|e| e.path())
        .find(|p| p.extension().is_some_and(|e| e == "tile"))
        .unwrap();
    std::fs::write(&body, vec![0; state.bodies.len()])?;
    let recovered = GeoTileFetcher::new(config(root.path(), Some(template)))?;
    let result = recovered
        .fetch(Provider::OpenStreetMap, key, &cancel)
        .await?;
    assert_eq!(&*result.bytes, &*state.bodies);
    assert_eq!(state.requests.load(Ordering::Relaxed), 3);
    assert!(recovered.stats()?.body_bytes <= BODY_BYTES);
    server.abort();
    Ok(())
}
#[tokio::test]
async fn cancellation_missing_token_disabled_and_refused_provider_never_call_public_services()
-> Result<()> {
    let root = tempfile::tempdir()?;
    let (template, state, server) = fixture(true, Duration::from_millis(100)).await?;
    let mut cfg = config(root.path(), Some(template));
    cfg.network = false;
    let disabled = GeoTileFetcher::new(cfg.clone())?;
    let key = TileKey { z: 0, x: 0, y: 0 };
    let cancel = CancellationToken::new();
    assert!(
        disabled
            .fetch(Provider::OpenStreetMap, key, &cancel)
            .await
            .unwrap_err()
            .to_string()
            .contains("disabled")
    );
    cfg.network = true;
    let fetcher = GeoTileFetcher::new(cfg)?;
    assert!(
        fetcher
            .fetch(Provider::MapboxSatellite, key, &cancel)
            .await
            .unwrap_err()
            .to_string()
            .contains("RERUN_MAPBOX_ACCESS_TOKEN")
    );
    assert_eq!(state.requests.load(Ordering::Relaxed), 0);
    let cancelled = CancellationToken::new();
    cancelled.cancel();
    assert!(
        fetcher
            .fetch(Provider::OpenStreetMap, key, &cancelled)
            .await
            .is_err()
    );
    assert_eq!(state.requests.load(Ordering::Relaxed), 0);
    let request = fetcher.fetch(Provider::OpenStreetMap, key, &cancel);
    let cancelled = async {
        tokio::time::sleep(Duration::from_millis(20)).await;
        cancel.cancel();
    };
    let (result, _) = tokio::join!(request, cancelled);
    assert!(result.unwrap_err().to_string().contains("cancelled"));
    let active = CancellationToken::new();
    assert!(
        fetcher
            .fetch(Provider::OpenStreetMap, key, &active)
            .await
            .unwrap_err()
            .to_string()
            .contains("HTTP403")
    );
    let before = state.requests.load(Ordering::Relaxed);
    assert!(
        fetcher
            .fetch(Provider::OpenStreetMap, key, &active)
            .await
            .is_err()
    );
    assert_eq!(state.requests.load(Ordering::Relaxed), before);
    server.abort();
    Ok(())
}
#[tokio::test]
async fn explicit_offline_provider_and_loans_retain_shared_reservation_until_body_release()
-> Result<()> {
    struct Held(Arc<AtomicU64>);
    impl Drop for Held {
        fn drop(&mut self) {
            self.0.fetch_sub(SERVICE_MEMORY_BYTES, Ordering::AcqRel);
        }
    }
    let root = tempfile::tempdir()?;
    let offline = root.path().join("original-derived-tiles");
    std::fs::create_dir_all(offline.join("0/0"))?;
    std::fs::write(
        offline.join("tileset.json"),
        r#"{"name":"Local test pixels","attribution":"Explicit synthetic tile fixture"}"#,
    )?;
    std::fs::write(offline.join("0/0/0.png"), png())?;
    let used = Arc::new(AtomicU64::new(0));
    let counter = used.clone();
    let mut cfg = config(root.path(), None);
    cfg.network = false;
    cfg.offline = Some(offline);
    cfg.reserve = Arc::new(move |bytes| {
        assert_eq!(bytes, SERVICE_MEMORY_BYTES);
        counter.fetch_add(bytes, Ordering::AcqRel);
        Ok(Arc::new(Held(counter.clone())))
    });
    let fetcher = GeoTileFetcher::new(cfg)?;
    let data = fetcher
        .fetch(
            Provider::OpenStreetMap,
            TileKey { z: 0, x: 0, y: 0 },
            &CancellationToken::new(),
        )
        .await?;
    assert_eq!(
        fetcher.effective_provider(Provider::OpenStreetMap),
        "Local test pixels"
    );
    assert_eq!(
        fetcher.attribution(Provider::OpenStreetMap),
        "Explicit synthetic tile fixture"
    );
    assert_eq!(used.load(Ordering::Acquire), SERVICE_MEMORY_BYTES);
    drop(fetcher);
    assert_eq!(used.load(Ordering::Acquire), SERVICE_MEMORY_BYTES);
    drop(data);
    assert_eq!(used.load(Ordering::Acquire), 0);
    Ok(())
}
#[test]
fn hostile_cache_fields_body_loans_and_expiry_are_bounded() -> Result<()> {
    let root = tempfile::tempdir()?;
    let mut cache = Cache::open(root.path(), Arc::new(()))?;
    let mut leases = Vec::new();
    for _ in 0..8 {
        leases.push(cache.charge(MAX_TILE_BYTES)?);
    }
    assert!(cache.charge(1).is_err());
    drop(leases.pop());
    assert!(cache.charge(MAX_TILE_BYTES).is_ok());
    drop(leases);
    assert_eq!(cache.budget.used.load(Ordering::Acquire), 0);
    let mut headers = reqwest::header::HeaderMap::new();
    assert_eq!(expiry(&headers, 10), 10 + SEVEN_DAYS);
    headers.insert(reqwest::header::CACHE_CONTROL, "max-age=0".parse()?);
    assert_eq!(expiry(&headers, 10), 10);
    headers.insert(
        reqwest::header::CACHE_CONTROL,
        "max-age=604800, no-cache".parse()?,
    );
    assert_eq!(expiry(&headers, 10), 10);
    assert!(
        GeoTileFetcher::new(config(
            root.path(),
            Some("http://example.org/{z}/{x}/{y}.png".into())
        ))
        .is_err()
    );
    assert!(TileKey { z: 20, x: 0, y: 0 }.validate().is_err());
    Ok(())
}

#[tokio::test]
async fn cached_offline_tiles_cannot_bypass_removed_or_changed_attribution() -> Result<()> {
    let root = tempfile::tempdir()?;
    let offline = root.path().join("originals");
    std::fs::create_dir_all(offline.join("0/0"))?;
    std::fs::write(offline.join("0/0/0.png"), png())?;
    let metadata = offline.join("tileset.json");
    std::fs::write(
        &metadata,
        r#"{"name":"Local fixture","attribution":"Original public-domain fixture"}"#,
    )?;
    let mut options = config(root.path(), None);
    options.network = false;
    options.offline = Some(offline);
    let fetcher = GeoTileFetcher::new(options)?;
    let cancel = CancellationToken::new();
    let key = TileKey { z: 0, x: 0, y: 0 };
    let first = fetcher.fetch(Provider::OpenStreetMap, key, &cancel).await?;
    assert_eq!(fetcher.stats()?.disk_entries, 1);
    std::fs::remove_file(&metadata)?;
    assert!(
        fetcher
            .fetch(Provider::OpenStreetMap, key, &cancel)
            .await
            .is_err()
    );
    std::fs::write(
        &metadata,
        r#"{"name":"Local fixture","attribution":"Corrected public-domain attribution"}"#,
    )?;
    let second = fetcher.fetch(Provider::OpenStreetMap, key, &cancel).await?;
    assert_eq!(&*first.bytes, &*second.bytes);
    assert_eq!(
        fetcher.stats()?.disk_entries,
        2,
        "Changed source attribution must bind a new cache namespace"
    );
    assert_eq!(
        fetcher.attribution(Provider::OpenStreetMap),
        "Corrected public-domain attribution"
    );
    Ok(())
}
