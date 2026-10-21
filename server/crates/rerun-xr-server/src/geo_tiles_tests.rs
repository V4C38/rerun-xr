use super::*;
fn payload(center: [f64; 2]) -> Arc<geo_session::Payload> {
    Arc::new(geo_session::Payload {
        type_: "geo",
        version: 1,
        view_id: 7,
        source_store_id: "synthetic-offline-tile-test".into(),
        timeline: "recording".into(),
        feature_revision: 1,
        viewport_revision: 1,
        control_id: 0,
        center,
        zoom: 0.,
        default_center: [0., 0.],
        default_zoom: 0.,
        requested_provider: rerun_xr_geo::tiles::Provider::OpenStreetMap,
        provider: "Synthetic offline fixture".into(),
        provider_reason: None,
        source_reason: None,
        attribution: "Synthetic fixture, no public provider".into(),
        tiles: Vec::new(),
        features: Arc::new(Vec::new()),
        mercator_clamped: 0,
        longitude_wrapped: 0,
    })
}
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn geo_tile_jobs_cancel_join_bound_sources_and_release_encoded_loans() -> Result<()> {
    let root = tempfile::tempdir()?;
    let offline = root.path().join("tiles");
    std::fs::create_dir_all(offline.join("0/0"))?;
    std::fs::write(
        offline.join("tileset.json"),
        r#"{"name":"Synthetic offline fixture","attribution":"Synthetic fixture, no public provider"}"#,
    )?;
    std::fs::write(
        offline.join("0/0/0.png"),
        include_bytes!("../../../../tests/fixtures/depth-formats/u8.png"),
    )?;
    let budget = rerun_xr_ingest::paging::budget::PageBudget::new(96 * 1024 * 1024)?;
    let charged = budget.clone();
    let service = Service::new(Config {
        cache: root.path().join("cache"),
        offline: Some(offline),
        network: false,
        mapbox_token: None,
        user_agent: "RerunXR local-only actor regression".into(),
        reserve: Arc::new(move |bytes| Ok(charged.reserve(bytes)? as MemoryLease)),
        osm_template: None,
    })?;
    let mut jobs = Jobs::new(Some(service.clone()));
    let mut state = geo_session::State::default();
    state.enabled = true;
    for index in 0..100 {
        state.payloads.insert(7, payload([0., index as f64]));
        jobs.sync(&state)?;
        assert!(
            jobs.tasks.len() <= 1,
            "Cancelled jobs were replaced before they had joined"
        );
        tokio::task::yield_now().await;
    }
    let expected = state.payloads[&7].tile_key()?;
    let deadline = tokio::time::Instant::now() + Duration::from_secs(5);
    loop {
        jobs.sync(&state)?;
        if let Ok(Some(result)) =
            tokio::time::timeout(Duration::from_millis(20), jobs.rx.recv()).await
            && jobs.complete(&mut state, result, usize::MAX)?
        {
            break;
        }
        ensure!(
            tokio::time::Instant::now() < deadline,
            "Latest viewport did not progress after cancellation"
        );
    }
    assert_eq!(state.payloads[&7].tile_key()?, expected);
    assert!(!state.payloads[&7].tiles.is_empty());
    assert_eq!(
        state.encoded.len(),
        1,
        "World-wrap placements should share the immutable IMG"
    );
    let encoded = state.encoded.values().next().unwrap();
    assert_eq!(Header::decode(&encoded.bytes)?.fourcc, *b"IMG ");
    assert!(
        budget.used() > rerun_xr_geo::tiles::SERVICE_MEMORY_BYTES,
        "Encoded transfer was not independently charged"
    );
    // A queued smaller texture budget cannot be undone by old same-viewport tiles.
    let pixels=state.encoded_pixels();
    let mut queued=state.clone();queued.pixel_limit=pixels-1;
    queued.inherit_delivery(&state,&HashSet::from([7]));
    assert_eq!(queued.pixel_limit,pixels-1);
    assert!(geo_session::validate(&queued).is_err(),"lowered quota accepted old resident background");
    // Simulate a job admitted before that background completed. Final publication
    // must reject atomically rather than restore an over-quota epoch or kill source state.
    queued.encoded.clear();
    for payload in queued.payloads.values_mut(){Arc::make_mut(payload).tiles.clear();}
    geo_session::validate(&queued)?;
    assert!(queued.inherit(&state).is_err());
    assert!(queued.encoded.is_empty()&&queued.payloads[&7].tiles.is_empty(),"failed inheritance mutated the admitted candidate");
    assert_eq!(state.encoded_pixels(),pixels,"failed quota admission changed committed background");
    state.clear();
    jobs.sync(&state)?;
    assert!(state.encoded.is_empty());
    drop(jobs);
    drop(service);
    let deadline = tokio::time::Instant::now() + Duration::from_secs(5);
    while budget.used() > 0 {
        ensure!(
            tokio::time::Instant::now() < deadline,
            "Cancelled map tasks retained source/encoded leases"
        );
        tokio::time::sleep(Duration::from_millis(10)).await;
    }
    Ok(())
}
#[test]
fn geo_encoded_arena_never_silently_overcommits() -> Result<()> {
    let pool = Arc::new(WireBudget {
        used: std::sync::atomic::AtomicU64::new(0),
    });
    let first = pool.reserve(WIRE_BYTES)?;
    assert!(pool.reserve(1).is_err());
    drop(first);
    assert!(pool.reserve(WIRE_BYTES).is_ok());
    Ok(())
}
