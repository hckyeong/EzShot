mod description;
use super::*;
use std::io::BufReader;

#[derive(Debug)]
pub struct Description {
    pub configuration: Vec<u8>,
    pub rate: u32,
    pub channels: u32,
}

#[derive(Clone, Copy, Debug)]
pub struct Edit {
    pub duration: u64,
    pub media_time: i64,
}

pub struct AudioReader {
    file: BufReader<File>,
    file_position: Option<u64>,
    pub timescale: u32,
    pub movie_scale: u32,
    pub duration_ticks: i64,
    pub descriptions: Vec<Description>,
    pub samples: Vec<Sample>,
    pub edits: Vec<Edit>,
}

impl AudioReader {
    // 첫 활성 오디오 트랙의 압축 패킷 색인·코덱 설정·편집 목록만 읽습니다.
    pub fn open(path: &Path, cancel: &AtomicBool) -> Result<Self> {
        let FileIndex {
            mut file,
            metadata,
            media,
            movie_scale,
            fragments,
        } = read_index(path, true, cancel)?;
        for atom in Atoms::new(&metadata) {
            check_cancel(cancel)?;
            let atom = atom?;
            if atom.kind != *b"trak" {
                continue;
            }
            let mdia = required(atom.data, *b"mdia")?;
            let mut handler = Cursor::new(required(mdia, *b"hdlr")?);
            handler.take(8)?;
            if handler.take(4)? != b"soun" {
                continue;
            }
            let mut tkhd = Cursor::new(required(atom.data, *b"tkhd")?);
            let flags = tkhd.u32()?;
            if flags >> 24 > 1 {
                return Err(Error::Unsupported("오디오 트랙 헤더 버전"));
            }
            if flags & 1 == 0 {
                continue;
            }
            tkhd.take(if flags >> 24 == 0 { 8 } else { 16 })?;
            let track_id = tkhd.u32()?;
            let (timescale, duration) = metadata::time_header(required(mdia, *b"mdhd")?)?;
            let minf = required(mdia, *b"minf")?;
            metadata::validate_data_reference(minf)?;
            let stbl = required(minf, *b"stbl")?;
            if find(stbl, *b"ctts")?.is_some() {
                return Err(Error::Unsupported("오디오 표시 순서 오프셋"));
            }
            let descriptions = description::parse(required(stbl, *b"stsd")?)?;
            let samples = if fragments.is_empty() {
                let (samples, _) = tables::parse(
                    stbl,
                    timescale,
                    TimeOffset::default(),
                    descriptions.len(),
                    &media,
                    cancel,
                )?;
                samples
            } else {
                fragments::validate_empty_tables(stbl)?;
                fragments::parse(
                    &mut file,
                    fragments::TrackIndex {
                        id: track_id,
                        scale: timescale,
                        descriptions: descriptions.len(),
                        metadata: &metadata,
                        fragments: &fragments,
                        media: &media,
                    },
                    cancel,
                )?
            };
            let edits = edits(atom.data)?;
            let duration_ticks = if edits.is_empty() && fragments.is_empty() {
                ticks(i128::from(duration), timescale)?
            } else if edits.is_empty() {
                ticks(i128::from(duration), timescale)?.max(
                    samples
                        .iter()
                        .map(|sample| sample.decode_ticks.saturating_add(sample.duration_ticks))
                        .max()
                        .unwrap_or(0),
                )
            } else {
                let total = edits.iter().try_fold(0u64, |sum, edit| {
                    sum.checked_add(edit.duration).ok_or(Error::Limit)
                })?;
                ticks(i128::from(total), movie_scale)?
            };
            return Ok(Self {
                file: BufReader::with_capacity(64 * 1024, file),
                file_position: None,
                timescale,
                movie_scale,
                duration_ticks,
                descriptions,
                samples,
                edits,
            });
        }
        Err(Error::Unsupported("활성 오디오 트랙이 없는 MP4"))
    }

    // 검증된 압축 패킷 위치를 읽기 버퍼 안에서 이동하고 성공한 끝 위치만 기억합니다.
    pub fn read_packet(
        &mut self,
        index: usize,
        output: &mut Vec<u8>,
        cancel: &AtomicBool,
    ) -> Result<Sample> {
        check_cancel(cancel)?;
        let sample = *self
            .samples
            .get(index)
            .ok_or(Error::Invalid("오디오 패킷 번호 범위"))?;
        let relative = self.file_position.take().and_then(|position| {
            i64::try_from(i128::from(sample.offset) - i128::from(position)).ok()
        });
        if let Some(relative) = relative {
            self.file.seek_relative(relative)?;
        } else {
            self.file.seek(SeekFrom::Start(sample.offset))?;
        }
        read_payload(&mut self.file, sample.size as usize, output, cancel)?;
        self.file_position = Some(sample.offset + u64::from(sample.size));
        Ok(sample)
    }

    // 반올림된 시각 대신 원본 미디어 시간 단위의 디코딩 위치를 제공합니다.
    pub fn decode_units(&self, index: usize) -> Option<i64> {
        self.samples.get(index).map(|sample| sample.decode_units)
    }

    // 편집 시작 시각 직전의 패킷을 찾아 컨테이너 시각과 해독 표본 좌표를 구분합니다.
    pub fn begin_packet(&self, media_time: i64) -> usize {
        self.samples
            .partition_point(|sample| sample.decode_units <= media_time)
            .saturating_sub(1)
    }

    // 편집 끝과 원본 패킷 시각을 분수 상태로 비교해 마지막 포함 패킷 다음 위치를 찾습니다.
    pub fn end_packet(&self, edit: Edit) -> usize {
        self.samples.partition_point(|sample| {
            (i128::from(sample.decode_units) - i128::from(edit.media_time))
                * i128::from(self.movie_scale)
                < i128::from(edit.duration) * i128::from(self.timescale)
        })
    }
}

// 32·64비트 편집 목록을 읽고 빈 구간과 실제 원본 구간을 별도로 보존합니다.
fn edits(track: &[u8]) -> Result<Vec<Edit>> {
    let Some(edts) = find(track, *b"edts")? else {
        return Ok(Vec::new());
    };
    let Some(elst) = find(edts, *b"elst")? else {
        return Ok(Vec::new());
    };
    let mut c = Cursor::new(elst);
    let version = c.u8()?;
    if c.take(3)? != [0, 0, 0] || version > 1 {
        return Err(Error::Unsupported("오디오 편집 목록 버전·플래그"));
    }
    let count = c.u32()? as usize;
    if count > 65536 {
        return Err(Error::Limit);
    }
    let size = if version == 0 { 12 } else { 20 };
    if c.rest().len() != count * size {
        return Err(Error::Invalid("오디오 편집 목록 길이"));
    }
    let mut result = Vec::new();
    result.try_reserve_exact(count).map_err(|_| Error::Limit)?;
    for _ in 0..count {
        let (duration, media_time) = if version == 0 {
            (u64::from(c.u32()?), i64::from(c.u32()? as i32))
        } else {
            (c.u64()?, c.u64()? as i64)
        };
        if media_time < -1 {
            return Err(Error::Invalid("오디오 편집 시작 위치"));
        }
        if c.u32()? != 65536 {
            return Err(Error::Unsupported("오디오 편집 목록의 정지·배속"));
        }
        result.push(Edit {
            duration,
            media_time,
        });
    }
    Ok(result)
}

#[cfg(test)]
mod tests {
    use super::*;

    // 같은 압축 패킷을 번갈아 읽어 작은 파일 읽기와 버퍼 재사용의 비용을 비교합니다.
    #[test]
    #[ignore = "외부 MP4 오디오 표본을 지정하는 성능 검사"]
    fn packet_io_benchmark() {
        use std::io::BufReader;
        use std::time::Instant;
        let path = std::env::var("EZSHOT_MP4_AUDIO_FILE").unwrap();
        let cancel = AtomicBool::new(false);
        let index = AudioReader::open(Path::new(&path), &cancel).unwrap();
        let mut expected = None;
        for run in 0..7 {
            for buffered in if run % 2 == 0 {
                [false, true]
            } else {
                [true, false]
            } {
                let mut file = File::open(&path).unwrap();
                let mut reader = BufReader::with_capacity(64 * 1024, File::open(&path).unwrap());
                let mut position = 0u64;
                let mut output = Vec::new();
                let mut count = 0u64;
                let mut sum = 0u64;
                let start = Instant::now();
                for sample in &index.samples {
                    if buffered {
                        reader
                            .seek_relative(
                                (i128::from(sample.offset) - i128::from(position))
                                    .try_into()
                                    .unwrap(),
                            )
                            .unwrap();
                        output.resize(sample.size as usize, 0);
                        read_chunks(&mut reader, &mut output, &cancel).unwrap();
                        position = sample.offset + u64::from(sample.size);
                    } else {
                        read_sample(&mut file, *sample, &mut output, &cancel).unwrap();
                    }
                    count += output.len() as u64;
                    sum += output.iter().map(|&byte| u64::from(byte)).sum::<u64>();
                }
                let elapsed = start.elapsed().as_secs_f64() * 1000.0;
                assert_eq!(*expected.get_or_insert((count, sum)), (count, sum));
                println!(
                    "회차 {run}, 버퍼 {buffered}, 시간 {elapsed:.6}ms, 바이트 {count}, 합 {sum}"
                );
            }
        }
    }

    // 편집 검사 문서의 상자에 실제 크기를 기록합니다.
    fn atom(kind: &[u8; 4], body: &[u8]) -> Vec<u8> {
        let mut bytes = ((body.len() + 8) as u32).to_be_bytes().to_vec();
        bytes.extend_from_slice(kind);
        bytes.extend_from_slice(body);
        bytes
    }

    // 64비트 위치·빈 구간을 보존하고 개수·속도·음수 위치의 오류를 거절합니다.
    #[test]
    fn edits_preserve_precision_and_reject_invalid_fields() {
        let mut body = vec![1, 0, 0, 0, 0, 0, 0, 2];
        for (duration, time) in [(375u64, -1i64), (1000, 1i64 << 40)] {
            body.extend(duration.to_be_bytes());
            body.extend(time.to_be_bytes());
            body.extend(65536u32.to_be_bytes());
        }
        let wrap = |bytes: &[u8]| atom(b"edts", &atom(b"elst", bytes));
        let parsed = edits(&wrap(&body)).unwrap();
        assert_eq!(parsed.len(), 2);
        assert_eq!(parsed[0].media_time, -1);
        assert_eq!(parsed[1].media_time, 1i64 << 40);
        for length in 0..body.len() {
            assert!(edits(&wrap(&body[..length])).is_err());
        }
        let mut invalid = body.clone();
        invalid[24..28].copy_from_slice(&0u32.to_be_bytes());
        assert!(matches!(edits(&wrap(&invalid)), Err(Error::Unsupported(_))));
        let mut invalid = body;
        invalid[16..24].copy_from_slice(&(-2i64).to_be_bytes());
        assert!(matches!(edits(&wrap(&invalid)), Err(Error::Invalid(_))));
    }
}
