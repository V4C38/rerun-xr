use crate::{MAX_DISK, MAX_SECONDS, MAX_SOURCE_RATE, SAMPLE_RATE, SDK_REV};
use anyhow::{Context as _, Result, ensure};
use serde::{Deserialize, Serialize};
use std::{
    fs::File,
    io::{BufReader, BufWriter, Read, Seek, SeekFrom, Write},
    path::{Path, PathBuf},
};
const LEAF: u64 = 256;
const FAN: u64 = 16;
fn finite_lerp(a: f32, b: f32, t: f32) -> f32 {
    let value = a + (b - a) * t;
    if value.is_finite() {
        value
    } else {
        (f64::from(a) + (f64::from(b) - f64::from(a)) * f64::from(t)) as f32
    }
}

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct FileDigest {
    pub file: String,
    pub bytes: u64,
    pub blake3: String,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct AudioManifest {
    pub schema: u32,
    pub sdk_rev: String,
    pub source_hash: String,
    pub codec: String,
    pub source_rate: u32,
    pub source_channels: u32,
    pub source_frames: u64,
    pub output_rate: u32,
    pub output_channels: u32,
    pub output_frames: u64,
    pub nonfinite_samples: u64,
    pub skipped_packets: u64,
    pub disk_bytes: u64,
    pub files: Vec<FileDigest>,
    pub level_counts: Vec<u64>,
}
#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
pub struct WaveBucket {
    pub first_frame: u64,
    pub end_frame: u64,
    pub min: f32,
    pub max: f32,
}
#[derive(Clone, Copy)]
struct Extrema {
    min: f32,
    max: f32,
}
impl Extrema {
    fn empty() -> Self {
        Self {
            min: f32::INFINITY,
            max: f32::NEG_INFINITY,
        }
    }
    fn sample(&mut self, v: f32) {
        self.min = self.min.min(v);
        self.max = self.max.max(v);
    }
    fn merge(&mut self, v: Self) {
        self.min = self.min.min(v.min);
        self.max = self.max.max(v.max);
    }
    fn write(self, w: &mut impl Write) -> Result<()> {
        w.write_all(&self.min.to_le_bytes())?;
        w.write_all(&self.max.to_le_bytes())?;
        Ok(())
    }
    fn read(r: &mut impl Read) -> Result<Self> {
        let mut b = [0; 8];
        r.read_exact(&mut b)?;
        let v = Self {
            min: f32::from_le_bytes(b[..4].try_into()?),
            max: f32::from_le_bytes(b[4..].try_into()?),
        };
        ensure!(
            v.min.is_finite() && v.max.is_finite() && v.min <= v.max,
            "Invalid waveform extrema"
        );
        Ok(v)
    }
}
pub(crate) struct Spool {
    root: PathBuf,
    pcm: BufWriter<File>,
    mono: BufWriter<File>,
    leaf: BufWriter<File>,
    disk: u64,
    limit: u64,
    source_rate: u32,
    source_channels: u32,
    source_frames: u64,
    output_frames: u64,
    prior: [f32; 2],
    leaf_extrema: Extrema,
}
impl Spool {
    pub(crate) fn new(
        root: &Path,
        limit: u64,
        source_rate: u32,
        source_channels: u32,
    ) -> Result<Self> {
        ensure!(
            source_rate > 0 && source_rate <= MAX_SOURCE_RATE,
            "Unsupported source rate"
        );
        std::fs::create_dir(root)?;
        Ok(Self {
            root: root.to_owned(),
            pcm: BufWriter::with_capacity(64 * 1024, File::create(root.join("pcm.i16"))?),
            mono: BufWriter::with_capacity(64 * 1024, File::create(root.join("mono.f32"))?),
            leaf: BufWriter::with_capacity(8192, File::create(root.join("wave-0.bin"))?),
            disk: 0,
            limit,
            source_rate,
            source_channels,
            source_frames: 0,
            output_frames: 0,
            prior: [0.; 2],
            leaf_extrema: Extrema::empty(),
        })
    }
    fn admit(&mut self, bytes: u64) -> Result<()> {
        let n = self
            .disk
            .checked_add(bytes)
            .context("Audio disk overflow")?;
        ensure!(n <= self.limit, "Audio disk budget exceeded");
        self.disk = n;
        Ok(())
    }
    fn emit(&mut self, v: [f32; 2]) -> Result<()> {
        self.admit(4)?;
        for s in v {
            let q = (s.clamp(-1., 1.) * 32768.).round().clamp(-32768., 32767.) as i16;
            self.pcm.write_all(&q.to_le_bytes())?;
        }
        self.output_frames += 1;
        Ok(())
    }
    pub(crate) fn push(&mut self, frame: [f32; 2]) -> Result<()> {
        ensure!(
            self.source_frames < u64::from(self.source_rate) * MAX_SECONDS,
            "Audio exceeds one-hour source limit"
        );
        self.admit(4)?;
        let mono = frame[0] * 0.5 + frame[1] * 0.5;
        ensure!(mono.is_finite(), "Invalid mixed audio sample");
        self.mono.write_all(&mono.to_le_bytes())?;
        self.leaf_extrema.sample(mono);
        let i = self.source_frames;
        if i > 0 {
            while u128::from(self.output_frames) * u128::from(self.source_rate)
                < u128::from(i) * u128::from(SAMPLE_RATE)
            {
                let p = u128::from(self.output_frames) * u128::from(self.source_rate)
                    - u128::from(i - 1) * u128::from(SAMPLE_RATE);
                let t = p as f32 / SAMPLE_RATE as f32;
                self.emit([
                    finite_lerp(self.prior[0], frame[0], t),
                    finite_lerp(self.prior[1], frame[1], t),
                ])?;
            }
        }
        self.prior = frame;
        self.source_frames += 1;
        if self.source_frames.is_multiple_of(LEAF) {
            self.admit(8)?;
            self.leaf_extrema.write(&mut self.leaf)?;
            self.leaf_extrema = Extrema::empty();
        }
        Ok(())
    }
    pub(crate) fn finish(
        mut self,
        source_hash: String,
        codec: String,
        nonfinite_samples: u64,
        skipped_packets: u64,
    ) -> Result<AudioManifest> {
        ensure!(self.source_frames > 0, "Audio track is empty");
        while u128::from(self.output_frames) * u128::from(self.source_rate)
            < u128::from(self.source_frames) * u128::from(SAMPLE_RATE)
        {
            self.emit(self.prior)?;
        }
        if !self.source_frames.is_multiple_of(LEAF) {
            self.admit(8)?;
            self.leaf_extrema.write(&mut self.leaf)?;
        }
        self.pcm.flush()?;
        self.mono.flush()?;
        self.leaf.flush()?;
        let mut counts = vec![self.source_frames.div_ceil(LEAF)];
        while *counts.last().unwrap() > 1 {
            let level = counts.len();
            let mut src = BufReader::new(File::open(
                self.root.join(format!("wave-{}.bin", level - 1)),
            )?);
            let count = *counts.last().unwrap();
            let next = count.div_ceil(FAN);
            self.admit(next * 8)?;
            let mut dst =
                BufWriter::new(File::create(self.root.join(format!("wave-{level}.bin")))?);
            for node in 0..next {
                let mut ext = Extrema::empty();
                for _ in node * FAN..((node + 1) * FAN).min(count) {
                    ext.merge(Extrema::read(&mut src)?);
                }
                ext.write(&mut dst)?;
            }
            dst.flush()?;
            counts.push(next);
        }
        let names = ["pcm.i16".to_owned(), "mono.f32".to_owned()]
            .into_iter()
            .chain((0..counts.len()).map(|n| format!("wave-{n}.bin")));
        let mut files = Vec::new();
        for name in names {
            files.push(digest(&self.root, &name)?);
        }
        let mut manifest = AudioManifest {
            schema: 1,
            sdk_rev: SDK_REV.to_owned(),
            source_hash,
            codec,
            source_rate: self.source_rate,
            source_channels: self.source_channels,
            source_frames: self.source_frames,
            output_rate: SAMPLE_RATE,
            output_channels: 2,
            output_frames: self.output_frames,
            nonfinite_samples,
            skipped_packets,
            disk_bytes: self.disk,
            files,
            level_counts: counts,
        };
        // Include bounded manifest overhead in admission before publishing completion.
        let preliminary = serde_json::to_vec(&manifest)?;
        self.admit(preliminary.len() as u64 + 128)?;
        manifest.disk_bytes = self.disk;
        let bytes = serde_json::to_vec(&manifest)?;
        ensure!(bytes.len() < 16 * 1024, "Audio manifest overflow");
        let mut f = File::create(self.root.join("manifest.json"))?;
        f.write_all(&bytes)?;
        f.sync_all()?;
        Ok(manifest)
    }
}
pub fn digest(root: &Path, name: &str) -> Result<FileDigest> {
    let mut f = File::open(root.join(name))?;
    let mut h = blake3::Hasher::new();
    let mut b = [0; 64 * 1024];
    let mut bytes = 0;
    loop {
        let n = f.read(&mut b)?;
        if n == 0 {
            break;
        }
        h.update(&b[..n]);
        bytes += n as u64;
    }
    Ok(FileDigest {
        file: name.to_owned(),
        bytes,
        blake3: h.finalize().to_hex().to_string(),
    })
}
/// Opening validates all sizes and hashes once. The caller keeps the cache directory leased.
/// Queries subsequently read at most 1024 buckets and logarithmic index nodes, never full PCM.
pub struct AudioReader {
    root: PathBuf,
    pub manifest: AudioManifest,
}
impl AudioReader {
    pub fn open(root: &Path) -> Result<Self> {
        let meta = std::fs::symlink_metadata(root.join("manifest.json"))?;
        ensure!(
            meta.is_file() && meta.len() <= 16 * 1024,
            "Invalid audio manifest size"
        );
        let m: AudioManifest = serde_json::from_reader(File::open(root.join("manifest.json"))?)?;
        ensure!(
            m.schema == 1 && m.sdk_rev == SDK_REV,
            "Audio cache SDK/schema mismatch"
        );
        ensure!(
            (1..=MAX_SOURCE_RATE).contains(&m.source_rate) && (1..=32).contains(&m.source_channels),
            "Invalid audio source format"
        );
        ensure!(
            m.source_frames > 0 && m.source_frames <= u64::from(m.source_rate) * MAX_SECONDS,
            "Invalid audio source duration"
        );
        ensure!(
            m.output_rate == SAMPLE_RATE
                && m.output_channels == 2
                && m.output_frames
                    == (u128::from(m.source_frames) * u128::from(SAMPLE_RATE))
                        .div_ceil(u128::from(m.source_rate)) as u64,
            "Invalid resampled extent"
        );
        ensure!(
            m.source_hash.len() == 64 && m.source_hash.bytes().all(|v| v.is_ascii_hexdigit()),
            "Invalid source hash"
        );
        let mut counts = vec![m.source_frames.div_ceil(LEAF)];
        while *counts.last().unwrap() > 1 {
            counts.push(counts.last().unwrap().div_ceil(FAN));
        }
        ensure!(
            m.level_counts == counts && m.files.len() == counts.len() + 2,
            "Invalid waveform index shape"
        );
        let mut total = 0_u64;
        for (i, d) in m.files.iter().enumerate() {
            let (name, size) = match i {
                0 => ("pcm.i16".to_owned(), m.output_frames * 4),
                1 => ("mono.f32".to_owned(), m.source_frames * 4),
                n => (format!("wave-{}.bin", n - 2), counts[n - 2] * 8),
            };
            ensure!(
                d.file == name && d.bytes == size,
                "Invalid audio cache file shape"
            );
            let path = root.join(&d.file);
            let meta = std::fs::symlink_metadata(&path)?;
            ensure!(
                meta.is_file() && meta.len() == size,
                "Invalid audio cache file size"
            );
            let actual = digest(root, &d.file)?;
            ensure!(actual.blake3 == d.blake3, "Audio cache checksum mismatch");
            total = total
                .checked_add(size)
                .context("Audio cache accounting overflow")?;
        }
        ensure!(
            total <= m.disk_bytes && m.disk_bytes <= MAX_DISK,
            "Invalid audio cache accounting"
        );
        Ok(Self {
            root: root.to_owned(),
            manifest: m,
        })
    }
    pub fn pcm_chunk(&self, index: u32) -> Result<Vec<i16>> {
        let first = u64::from(index) * u64::from(SAMPLE_RATE);
        ensure!(
            first < self.manifest.output_frames,
            "Audio chunk outside asset"
        );
        let frames = (self.manifest.output_frames - first).min(u64::from(SAMPLE_RATE));
        let mut f = File::open(self.root.join("pcm.i16"))?;
        f.seek(SeekFrom::Start(first * 4))?;
        let mut b = vec![0; frames as usize * 4];
        f.read_exact(&mut b)?;
        Ok(b.chunks_exact(2)
            .map(|s| i16::from_le_bytes([s[0], s[1]]))
            .collect())
    }
    pub fn waveform(&self, first: u64, end: u64, pixels: usize) -> Result<Vec<WaveBucket>> {
        ensure!(
            first < end && end <= self.manifest.source_frames,
            "Invalid audio waveform window"
        );
        ensure!(
            (1..=1024).contains(&pixels),
            "Waveform pixel budget exceeded"
        );
        let count = pixels.min((end - first) as usize);
        let mut out = Vec::with_capacity(count);
        let mut mono = File::open(self.root.join("mono.f32"))?;
        let mut levels = self
            .manifest
            .level_counts
            .iter()
            .enumerate()
            .map(|(i, _)| File::open(self.root.join(format!("wave-{i}.bin"))))
            .collect::<std::io::Result<Vec<_>>>()?;
        for i in 0..count {
            let start = first + ((end - first) as u128 * i as u128 / count as u128) as u64;
            let stop = first + ((end - first) as u128 * (i + 1) as u128 / count as u128) as u64;
            let mut at = start;
            let mut ext = Extrema::empty();
            while at < stop {
                let mut selected = None;
                let mut span = LEAF;
                for level in 0..levels.len() {
                    if at.is_multiple_of(span)
                        && at
                            .checked_add(span)
                            .is_some_and(|n| n <= stop && n <= self.manifest.source_frames)
                    {
                        selected = Some((level, span));
                    }
                    span = span.saturating_mul(FAN);
                }
                if let Some((level, span)) = selected {
                    let f = &mut levels[level];
                    f.seek(SeekFrom::Start((at / span) * 8))?;
                    ext.merge(Extrema::read(f)?);
                    at += span;
                } else {
                    let n = (LEAF - at % LEAF).min(stop - at);
                    let mut b = [0; 1024];
                    mono.seek(SeekFrom::Start(at * 4))?;
                    mono.read_exact(&mut b[..n as usize * 4])?;
                    for sample in b[..n as usize * 4].chunks_exact(4) {
                        let v = f32::from_le_bytes(sample.try_into()?);
                        ensure!(v.is_finite(), "Invalid waveform sample");
                        ext.sample(v);
                    }
                    at += n;
                }
            }
            out.push(WaveBucket {
                first_frame: start,
                end_frame: stop,
                min: ext.min,
                max: ext.max,
            });
        }
        Ok(out)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn finite_float_endpoints_never_turn_into_silent_nan() {
        assert_eq!(finite_lerp(f32::MAX, -f32::MAX, 0.), f32::MAX);
        assert_eq!(finite_lerp(f32::MAX, -f32::MAX, 0.5), 0.);
        assert_eq!(finite_lerp(f32::MAX, -f32::MAX, 1.), -f32::MAX);
    }
    #[test]
    fn exact_original_extrema_and_rational_resampling_across_chunks() -> Result<()> {
        let d = tempfile::tempdir()?;
        let root = d.path().join("audio");
        let mut s = Spool::new(&root, MAX_DISK, 44_100, 1)?;
        let samples: Vec<f32> = (0..100_003)
            .map(|i| ((i * 7919 % 65536) as f32 - 32768.) / 32768.)
            .collect();
        for v in &samples {
            s.push([*v; 2])?;
        }
        let m = s.finish("a".repeat(64), "pcm".into(), 0, 0)?;
        assert_eq!(m.output_frames, (100_003_u64 * 48_000).div_ceil(44_100));
        let r = AudioReader::open(&root)?;
        for window in [(0, 100_003, 37), (111, 89_077, 127), (255, 258, 3)] {
            for b in r.waveform(window.0, window.1, window.2)? {
                let expected = &samples[b.first_frame as usize..b.end_frame as usize];
                assert_eq!(
                    b.min,
                    expected.iter().copied().fold(f32::INFINITY, f32::min)
                );
                assert_eq!(
                    b.max,
                    expected.iter().copied().fold(f32::NEG_INFINITY, f32::max)
                );
            }
        }
        for chunk in 0..m.output_frames.div_ceil(48_000) as u32 {
            let pcm = r.pcm_chunk(chunk)?;
            for (n, frame) in pcm.chunks_exact(2).enumerate() {
                let out = u64::from(chunk) * 48_000 + n as u64;
                let p = out * 44_100;
                let a = (p / 48_000) as usize;
                let t = (p % 48_000) as f32 / 48_000.;
                let v = samples[a] + (samples[(a + 1).min(samples.len() - 1)] - samples[a]) * t;
                let expected = (v.clamp(-1., 1.) * 32768.).round().clamp(-32768., 32767.) as i16;
                assert_eq!(frame, [expected, expected]);
            }
        }
        std::fs::write(root.join("wave-0.bin"), [0; 8])?;
        assert!(AudioReader::open(&root).is_err());
        Ok(())
    }
    #[test]
    fn disk_budget_fails_before_growth() -> Result<()> {
        let d = tempfile::tempdir()?;
        let root = d.path().join("audio");
        let mut s = Spool::new(&root, 64, 48_000, 1)?;
        let mut failed = false;
        for _ in 0..100 {
            if s.push([0.; 2]).is_err() {
                failed = true;
                break;
            }
        }
        assert!(failed);
        assert!(s.disk <= 64);
        Ok(())
    }
}
