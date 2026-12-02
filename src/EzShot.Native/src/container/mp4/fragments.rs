use super::*;
use std::collections::BTreeMap;

pub(super) struct Fragment {
    pub offset: u64,
    pub body: Range<u64>,
}
pub(super) struct TrackIndex<'a> {
    pub id: u32,
    pub scale: u32,
    pub descriptions: usize,
    pub metadata: &'a [u8],
    pub fragments: &'a [Fragment],
    pub media: &'a [Range<u64>],
}
#[derive(Clone, Copy)]
struct Defaults {
    description: u32,
    duration: u32,
    size: u32,
    flags: u32,
}
struct Header {
    id: u32,
    base: u64,
    empty: bool,
    defaults: Defaults,
}

// 분할 전용 색인에는 초기 일반 샘플이 없는지 확인해 두 종류의 패킷을 누락하지 않습니다.
pub(super) fn validate_empty_tables(stbl: &[u8]) -> Result<()> {
    for kind in [*b"stts", *b"stsc"] {
        if required(stbl, kind)? != [0; 8] {
            return Err(Error::Unsupported("일반 샘플과 분할 샘플을 혼합한 MP4"));
        }
    }
    let offsets = find(stbl, *b"stco")?;
    let wide = find(stbl, *b"co64")?;
    if offsets.is_some() == wide.is_some() || offsets.or(wide).unwrap() != [0; 8] {
        return Err(Error::Unsupported("분할 초기 청크 표"));
    }
    let mut size = Cursor::new(required(stbl, *b"stsz")?);
    if size.u32()? != 0 {
        return Err(Error::Unsupported("분할 초기 크기 표 버전"));
    }
    size.u32()?;
    if size.u32()? != 0 || !size.rest().is_empty() || find(stbl, *b"stz2")?.is_some() {
        return Err(Error::Unsupported("분할 초기 크기 표"));
    }
    Ok(())
}

// 트랙별 기본값을 읽고 파일의 조각 메타데이터만 순차 순회해 압축 패킷 색인을 만듭니다.
pub(super) fn parse(
    file: &mut File,
    index: TrackIndex<'_>,
    cancel: &AtomicBool,
) -> Result<Vec<Sample>> {
    let defaults = defaults(required(index.metadata, *b"mvex")?)?;
    if !defaults.contains_key(&index.id) {
        return Err(Error::Invalid("분할 오디오 기본값 누락"));
    }
    let mut times = BTreeMap::new();
    let mut samples = Vec::new();
    let mut bytes = Vec::new();
    let mut total_metadata = index.metadata.len();
    let mut total_samples = 0usize;
    for fragment in index.fragments {
        check_cancel(cancel)?;
        let length =
            usize::try_from(fragment.body.end - fragment.body.start).map_err(|_| Error::Limit)?;
        total_metadata = total_metadata
            .checked_add(length)
            .filter(|&n| n <= MAX_METADATA)
            .ok_or(Error::Limit)?;
        file.seek(SeekFrom::Start(fragment.body.start))?;
        read_payload(file, length, &mut bytes, cancel)?;
        let mfhd = required(&bytes, *b"mfhd")?;
        if mfhd.len() != 8 || mfhd[..4] != [0; 4] {
            return Err(Error::Invalid("분할 영화 헤더"));
        }
        let mut implicit = fragment.offset;
        for atom in Atoms::new(&bytes) {
            check_cancel(cancel)?;
            let atom = atom?;
            if atom.kind != *b"traf" {
                continue;
            }
            let header = header(
                required(atom.data, *b"tfhd")?,
                &defaults,
                fragment.offset,
                implicit,
            )?;
            let previous = times.get(&header.id).copied();
            let mut time = decode_time(find(atom.data, *b"tfdt")?, previous)?;
            if previous.is_some_and(|previous| time < previous) {
                return Err(Error::Invalid("분할 디코딩 시각 역행"));
            }
            let mut position = header.base;
            let mut runs = 0;
            for child in Atoms::new(atom.data) {
                let child = child?;
                if matches!(&child.kind, b"senc" | b"saiz" | b"saio") {
                    return Err(Error::Unsupported("암호화된 MP4 조각"));
                }
                if child.kind != *b"trun" {
                    continue;
                }
                runs += 1;
                let mut run = Run {
                    header: &header,
                    index: &index,
                    time: &mut time,
                    position: &mut position,
                    total: &mut total_samples,
                    output: &mut samples,
                };
                run.parse(child.data, cancel)?;
            }
            if runs == 0 && !header.empty {
                return Err(Error::Invalid("분할 샘플 실행 표 누락"));
            }
            times.insert(header.id, time);
            implicit = position;
        }
    }
    if samples.is_empty() {
        return Err(Error::Invalid("분할 오디오 샘플 없음"));
    }
    Ok(samples)
}

// 유일한 트랙 식별자에 기본 설명 번호·길이·크기·의존성 플래그를 연결합니다.
fn defaults(mvex: &[u8]) -> Result<BTreeMap<u32, Defaults>> {
    let mut result = BTreeMap::new();
    for atom in Atoms::new(mvex) {
        let atom = atom?;
        if atom.kind != *b"trex" {
            continue;
        }
        let mut c = Cursor::new(atom.data);
        if c.u32()? != 0 {
            return Err(Error::Unsupported("분할 기본값 버전"));
        }
        let id = c.u32()?;
        let entry = Defaults {
            description: c.u32()?,
            duration: c.u32()?,
            size: c.u32()?,
            flags: c.u32()?,
        };
        if id == 0
            || entry.description == 0
            || !c.rest().is_empty()
            || result.len() >= 64
            || result.insert(id, entry).is_some()
        {
            return Err(Error::Invalid("분할 기본값 중복·범위"));
        }
    }
    Ok(result)
}

// 명시적·조각 상대·앞 트랙 뒤 위치를 구분하고 트랙의 선택적 기본값을 덮어씁니다.
fn header(
    bytes: &[u8],
    defaults: &BTreeMap<u32, Defaults>,
    moof: u64,
    implicit: u64,
) -> Result<Header> {
    let mut c = Cursor::new(bytes);
    let flags = c.u32()?;
    if flags & !0x03003b != 0 || flags & 0x020001 == 0x020001 {
        return Err(Error::Unsupported("분할 트랙 헤더 플래그"));
    }
    let id = c.u32()?;
    let mut entry = *defaults
        .get(&id)
        .ok_or(Error::Invalid("분할 트랙 기본값 없음"))?;
    let base = if flags & 1 != 0 {
        c.u64()?
    } else if flags & 0x020000 != 0 {
        moof
    } else {
        implicit
    };
    if flags & 2 != 0 {
        entry.description = c.u32()?;
    }
    if flags & 8 != 0 {
        entry.duration = c.u32()?;
    }
    if flags & 16 != 0 {
        entry.size = c.u32()?;
    }
    if flags & 32 != 0 {
        entry.flags = c.u32()?;
    }
    if !c.rest().is_empty() {
        return Err(Error::Invalid("분할 트랙 헤더 길이"));
    }
    Ok(Header {
        id,
        base,
        empty: flags & 0x010000 != 0,
        defaults: entry,
    })
}

// 32·64비트 디코딩 시작을 읽거나 이전 조각의 끝 시각을 이어 사용합니다.
fn decode_time(bytes: Option<&[u8]>, previous: Option<u64>) -> Result<u64> {
    let Some(bytes) = bytes else {
        return Ok(previous.unwrap_or(0));
    };
    let mut c = Cursor::new(bytes);
    let version = c.u32()?;
    let time = match version {
        0 => u64::from(c.u32()?),
        0x01000000 => c.u64()?,
        _ => return Err(Error::Unsupported("분할 시작 시각 버전")),
    };
    if !c.rest().is_empty() {
        return Err(Error::Invalid("분할 시작 시각 길이"));
    }
    Ok(time)
}

struct Run<'a, 'b> {
    header: &'a Header,
    index: &'a TrackIndex<'b>,
    time: &'a mut u64,
    position: &'a mut u64,
    total: &'a mut usize,
    output: &'a mut Vec<Sample>,
}
impl Run<'_, '_> {
    // 샘플별 덮어쓰기·부호 있는 오프셋을 계산하고 모든 패킷의 실제 미디어 경계를 검증합니다.
    fn parse(&mut self, bytes: &[u8], cancel: &AtomicBool) -> Result<()> {
        let mut c = Cursor::new(bytes);
        let full = c.u32()?;
        let version = full >> 24;
        let flags = full & 0xffffff;
        if version > 1 || flags & !0x000f05 != 0 || flags & 0x404 == 0x404 {
            return Err(Error::Unsupported("분할 실행 표 플래그"));
        }
        let count = c.u32()? as usize;
        *self.total = self
            .total
            .checked_add(count)
            .filter(|&n| n <= MAX_SAMPLES)
            .ok_or(Error::Limit)?;
        if self.header.empty && count != 0 {
            return Err(Error::Invalid("빈 조각 안의 샘플"));
        }
        if flags & 1 != 0 {
            *self.position =
                u64::try_from(i128::from(self.header.base) + i128::from(c.u32()? as i32))
                    .map_err(|_| Error::Limit)?;
        }
        let first_flags = if flags & 4 != 0 { Some(c.u32()?) } else { None };
        let row = (flags & 0xf00).count_ones() as usize * 4;
        if c.rest().len() != count.checked_mul(row).ok_or(Error::Limit)? {
            return Err(Error::Invalid("분할 실행 표 길이"));
        }
        let selected = self.header.id == self.index.id;
        if selected {
            if self.header.defaults.description == 0
                || self.header.defaults.description as usize > self.index.descriptions
            {
                return Err(Error::Invalid("분할 설명 번호"));
            }
            self.output.try_reserve(count).map_err(|_| Error::Limit)?;
        }
        for number in 0..count {
            if number.is_multiple_of(1024) {
                check_cancel(cancel)?;
            }
            let duration = if flags & 0x100 != 0 {
                c.u32()?
            } else {
                self.header.defaults.duration
            };
            let size = if flags & 0x200 != 0 {
                c.u32()?
            } else {
                self.header.defaults.size
            };
            let properties = if flags & 0x400 != 0 {
                c.u32()?
            } else if number == 0 {
                first_flags.unwrap_or(self.header.defaults.flags)
            } else {
                self.header.defaults.flags
            };
            let composition = if flags & 0x800 != 0 {
                let value = c.u32()?;
                if version == 1 {
                    i64::from(value as i32)
                } else {
                    i64::from(value)
                }
            } else {
                0
            };
            if duration == 0 || size == 0 || size as usize > MAX_PACKET {
                return Err(Error::Invalid("분할 샘플 길이·크기"));
            }
            let end = self
                .position
                .checked_add(u64::from(size))
                .ok_or(Error::Limit)?;
            let range = self
                .index
                .media
                .partition_point(|range| range.end <= *self.position);
            if !self
                .index
                .media
                .get(range)
                .is_some_and(|range| range.start <= *self.position && end <= range.end)
            {
                return Err(Error::Invalid("분할 샘플이 미디어 밖을 참조합니다."));
            }
            let next_time = self
                .time
                .checked_add(u64::from(duration))
                .ok_or(Error::Limit)?;
            if selected {
                let decode_ticks = ticks(i128::from(*self.time), self.index.scale)?;
                let end_ticks = ticks(i128::from(next_time), self.index.scale)?;
                self.output.push(Sample {
                    offset: *self.position,
                    size,
                    description: self.header.defaults.description - 1,
                    decode_ticks,
                    presentation_ticks: ticks(
                        i128::from(*self.time) + i128::from(composition),
                        self.index.scale,
                    )?,
                    duration_ticks: end_ticks - decode_ticks,
                    keyframe: properties & 0x10000 == 0,
                    decode_units: i64::try_from(*self.time).map_err(|_| Error::Limit)?,
                });
            }
            *self.position = end;
            *self.time = next_time;
        }
        Ok(())
    }
}
