mod block;
mod ebml;
mod metadata;

use super::{Error, Result, check_cancel};
use ebml::{Element, Reader};
use std::collections::{BTreeMap, VecDeque};
use std::ops::Range;
use std::path::Path;
use std::sync::atomic::AtomicBool;

const SEGMENT: u32 = 0x18538067;
const CLUSTER: u32 = 0x1f43b675;
const INFO: u32 = 0x1549a966;
const TRACKS: u32 = 0x1654ae6b;
const CUES: u32 = 0x1c53bb6b;
const SEEK_HEAD: u32 = 0x114d9b74;

#[derive(Default, Debug)]
pub struct Track {
    pub number: u64,
    pub kind: u64,
    pub codec: String,
    pub configuration: Vec<u8>,
    pub width: u32,
    pub height: u32,
    pub display_width: u64,
    pub display_height: u64,
    pub display_unit: u64,
    pub default_duration: u64,
    pub codec_delay: u64,
    pub seek_preroll: u64,
    pub offset: i64,
    pub matrix: u32,
    pub full_range: bool,
    pub bit_depth: u32,
    pub interlaced: bool,
    pub cropped: bool,
    pub projected: bool,
    pub encoded: bool,
    pub sample_rate: f64,
    pub output_sample_rate: Option<f64>,
    pub channels: u64,
    pub audio_depth: Option<u64>,
    pub emphasis: u64,
}
impl Track {
    // 원본 시간·코덱 지연·트랙 오프셋을 합친 뒤 한 번만 100ns 단위로 변환합니다.
    fn timestamp(&self, time: i128, scale: u64) -> Result<i64> {
        let ns = time
            .checked_mul(scale as i128)
            .and_then(|value| value.checked_add(self.offset as i128))
            .and_then(|value| value.checked_sub(self.codec_delay as i128))
            .ok_or(Error::Limit)?;
        i64::try_from(ns / 100).map_err(|_| Error::Limit)
    }
    // 표시 단위가 미상인 영상은 정사각형 픽셀로 표시하고 명시된 비율만 적용합니다.
    pub fn pixel_aspect(&self) -> Result<(u32, u32)> {
        if self.display_unit == 4 {
            return Ok((1, 1));
        }
        if ![0, 3].contains(&self.display_unit) {
            return Err(Error::Unsupported("물리 단위의 영상 표시 크기"));
        }
        let dw = if self.display_width == 0 {
            self.width as u64
        } else {
            self.display_width
        };
        let dh = if self.display_height == 0 {
            self.height as u64
        } else {
            self.display_height
        };
        ratio(
            dw.checked_mul(self.height as u64).ok_or(Error::Limit)?,
            dh.checked_mul(self.width as u64).ok_or(Error::Limit)?,
        )
    }
    // 나노초 기본 프레임 길이에서 손실 없이 프레임률 분수를 구합니다.
    pub fn frame_rate(&self) -> Result<(u32, u32)> {
        ratio(1_000_000_000, self.default_duration)
    }
}
#[derive(Clone, Copy)]
struct Cue {
    timestamp: i64,
    cluster: u64,
    relative: Option<u64>,
}
struct Header {
    segment: Element,
    first_cluster: Element,
    scale: u64,
    duration: Option<i64>,
    track: Track,
    has_audio: bool,
    cues: Vec<Cue>,
}
#[derive(Clone, Copy, Debug)]
pub struct Packet {
    pub presentation_ticks: i64,
    pub duration_ticks: i64,
    pub keyframe: bool,
    pub visible: bool,
    pub discard_padding_ns: i64,
    pub position: PacketPosition,
}
#[derive(Clone, Copy, Debug)]
pub struct PacketPosition {
    cluster: Element,
    timestamp: u64,
    block: u64,
    lace: usize,
    track: u64,
}
struct Pending {
    range: Range<usize>,
    packet: Packet,
}
struct Cluster {
    element: Element,
    timestamp: Option<u64>,
}

pub struct MatroskaReader {
    reader: Reader,
    header: Header,
    cluster: Option<Cluster>,
    pending: VecDeque<Pending>,
    block: Vec<u8>,
    learned: BTreeMap<i64, Cue>,
    awaiting_keyframe: bool,
    skip_frames: usize,
}
impl MatroskaReader {
    // 헤더와 큐만 준비하고 압축 프레임 본문은 요청될 때 읽습니다.
    pub fn open(path: &Path, cancel: &AtomicBool) -> Result<Self> {
        Self::open_track(path, 1, cancel)
    }
    // 영상 유무와 관계없이 첫 활성 오디오 트랙을 독립적으로 엽니다.
    pub fn open_audio(path: &Path, cancel: &AtomicBool) -> Result<Self> {
        Self::open_track(path, 2, cancel)
    }
    // 공통 컨테이너 검증을 유지하면서 요청 종류의 트랙만 선택합니다.
    fn open_track(path: &Path, kind: u64, cancel: &AtomicBool) -> Result<Self> {
        let mut reader = Reader::open(path)?;
        let header = metadata::read(&mut reader, kind, cancel)?;
        if header.track.encoded {
            return Err(Error::Unsupported("Matroska 트랙 압축·암호화"));
        }
        Ok(Self {
            reader,
            header,
            cluster: None,
            pending: VecDeque::new(),
            block: Vec::new(),
            learned: BTreeMap::new(),
            awaiting_keyframe: false,
            skip_frames: 0,
        })
    }
    // 선택한 첫 영상 또는 오디오 트랙의 읽기 전용 정보를 제공합니다.
    pub fn track(&self) -> &Track {
        &self.header.track
    }
    // 구간에 기록된 전체 길이를 반환하고 길이 미기록 상태를 구분합니다.
    pub fn duration(&self) -> Option<i64> {
        self.header.duration
    }
    // 오디오 트랙의 존재 여부를 반환합니다.
    pub fn has_audio(&self) -> bool {
        self.header.has_audio
    }
    // 전체 영상 데이터를 선행 읽기하지 않았는지 검증할 누적 읽기 크기를 제공합니다.
    pub fn bytes_read(&self) -> u64 {
        self.reader.read_bytes()
    }
    // 파일에 포함된 영상 탐색 큐 개수를 반환합니다.
    pub fn cue_count(&self) -> usize {
        self.header.cues.len()
    }

    // 원본 큐와 이미 읽은 키프레임 중 목표 이전의 가장 가까운 위치를 선택합니다.
    pub fn seek(&mut self, ticks: i64, cancel: &AtomicBool) -> Result<()> {
        check_cancel(cancel)?;
        let target = ticks.saturating_sub(
            i64::try_from(self.header.track.seek_preroll / 100).map_err(|_| Error::Limit)?,
        );
        let end = self
            .header
            .cues
            .partition_point(|cue| cue.timestamp <= target);
        let declared = end.checked_sub(1).map(|index| self.header.cues[index]);
        let learned = self
            .learned
            .range(..=target)
            .next_back()
            .map(|(_, cue)| *cue);
        let cue = match (declared, learned) {
            (Some(a), Some(b)) => Some(if a.timestamp >= b.timestamp { a } else { b }),
            (a, b) => a.or(b),
        };
        self.pending.clear();
        self.skip_frames = 0;
        self.block.clear();
        self.cluster = None;
        let position = cue.map_or(self.header.first_cluster.header, |cue| cue.cluster);
        self.reader.seek(position)?;
        let item = self.reader.element(self.header.segment.end)?;
        if item.id != CLUSTER {
            return Err(Error::Invalid("탐색 큐의 위치에 클러스터가 없습니다."));
        }
        self.cluster = Some(Cluster {
            element: item,
            timestamp: None,
        });
        self.awaiting_keyframe = true;
        if let Some(relative) = cue.and_then(|cue| cue.relative) {
            let block = item.data.checked_add(relative).ok_or(Error::Limit)?;
            if block >= item.end {
                return Err(Error::Invalid("큐의 블록 위치가 클러스터 밖에 있습니다."));
            }
            for _ in 0..65_536 {
                check_cancel(cancel)?;
                let child = self.reader.element(item.end)?;
                if child.id == 0xe7 {
                    self.cluster.as_mut().unwrap().timestamp = Some(self.reader.unsigned(child)?);
                    break;
                }
                if [0xa3, 0xa0].contains(&child.id) {
                    return Err(Error::Invalid("블록 앞의 클러스터 시각이 없습니다."));
                }
                metadata::skip(&mut self.reader, child)?;
            }
            if self.cluster.as_ref().unwrap().timestamp.is_none() {
                return Err(Error::Limit);
            }
            self.reader.seek(block)?;
            let child = self.reader.element(item.end)?;
            if ![0xa3, 0xa0].contains(&child.id) {
                return Err(Error::Invalid("큐가 블록 시작을 가리키지 않습니다."));
            }
            self.reader.seek(block)?;
        }
        Ok(())
    }

    // 표본 탐색에 기록한 블록·레이스 위치를 복원하고 없으면 첫 클러스터로 돌아갑니다.
    pub fn restore(&mut self, position: Option<PacketPosition>, cancel: &AtomicBool) -> Result<()> {
        check_cancel(cancel)?;
        if let Some(p) = position
            && (p.track != self.header.track.number
                || p.cluster.header < self.header.segment.data
                || p.cluster.end > self.header.segment.end
                || p.block < p.cluster.data
                || p.block >= p.cluster.end
                || p.lace > 255)
        {
            return Err(Error::Invalid("오디오 패킷 복원 위치"));
        }
        self.pending.clear();
        self.block.clear();
        self.awaiting_keyframe = false;
        self.skip_frames = position.map_or(0, |p| p.lace);
        self.cluster = position.map(|p| Cluster {
            element: p.cluster,
            timestamp: Some(p.timestamp),
        });
        self.reader
            .seek(position.map_or(self.header.first_cluster.header, |p| p.block))
    }

    // 요청한 트랙의 다음 패킷만 읽으며 다른 트랙과 불필요한 메타데이터는 건너뜁니다.
    pub fn read_packet(
        &mut self,
        output: &mut Vec<u8>,
        cancel: &AtomicBool,
    ) -> Result<Option<Packet>> {
        for _ in 0..65_536 {
            check_cancel(cancel)?;
            if let Some(frame) = self.pending.pop_front() {
                if self.skip_frames > 0 {
                    self.skip_frames -= 1;
                    continue;
                }
                if self.awaiting_keyframe && !frame.packet.keyframe {
                    continue;
                }
                self.awaiting_keyframe = false;
                output.clear();
                output
                    .try_reserve(frame.range.len())
                    .map_err(|_| Error::Limit)?;
                output.extend_from_slice(&self.block[frame.range]);
                return Ok(Some(frame.packet));
            }
            if self.reader.position >= self.header.segment.end {
                return Ok(None);
            }
            if self
                .cluster
                .as_ref()
                .is_some_and(|cluster| self.reader.position >= cluster.element.end)
            {
                self.cluster = None;
            }
            let end = self
                .cluster
                .as_ref()
                .map_or(self.header.segment.end, |cluster| cluster.element.end);
            let item = self.reader.element(end)?;
            if top_level(item.id) {
                if self
                    .cluster
                    .as_ref()
                    .is_some_and(|cluster| !cluster.element.unknown)
                {
                    return Err(Error::Invalid(
                        "고정 크기 클러스터 안에 구간 요소가 있습니다.",
                    ));
                }
                self.cluster = None;
            }
            if item.id == CLUSTER {
                self.cluster = Some(Cluster {
                    element: item,
                    timestamp: None,
                });
                continue;
            }
            if self.cluster.is_none() {
                metadata::skip(&mut self.reader, item)?;
                continue;
            }
            match item.id {
                0xe7 => {
                    self.cluster.as_mut().unwrap().timestamp = Some(self.reader.unsigned(item)?)
                }
                0xa3 => {
                    if self.load_block(item, cancel)? {
                        self.queue_block(item.header, None, true, None, 0)?;
                    }
                }
                0xa0 => self.read_group(item, cancel)?,
                _ => (),
            }
            metadata::skip(&mut self.reader, item)?;
        }
        Err(Error::Limit)
    }

    // 트랙 번호를 먼저 확인하여 선택하지 않은 영상·오디오 본문은 읽지 않습니다.
    fn load_block(&mut self, item: Element, cancel: &AtomicBool) -> Result<bool> {
        self.reader.field_size(item, 64 * 1024 * 1024)?;
        let (number, _, unknown) = self.reader.vint(item.end, false)?;
        if unknown || number == 0 {
            return Err(Error::Invalid("블록 트랙 번호가 잘못됐습니다."));
        }
        if number != self.header.track.number {
            return Ok(false);
        }
        let length = usize::try_from(item.end - self.reader.position).map_err(|_| Error::Limit)?;
        self.reader
            .read_buffer(&mut self.block, length, item.end, cancel)?;
        Ok(true)
    }

    // 블록 그룹의 참조·길이·제거할 무음을 모아 패킷 시간과 패딩을 보존합니다.
    fn read_group(&mut self, parent: Element, cancel: &AtomicBool) -> Result<()> {
        self.reader.field_size(parent, 64 * 1024 * 1024)?;
        let mut loaded = false;
        let mut seen_block = false;
        let mut duration = None;
        let mut reference = false;
        let mut padding = 0;
        while self.reader.position < parent.end {
            check_cancel(cancel)?;
            let item = self.reader.element(parent.end)?;
            match item.id {
                0xa1 => {
                    if seen_block {
                        return Err(Error::Invalid("그룹에 블록이 중복됩니다."));
                    }
                    seen_block = true;
                    loaded = self.load_block(item, cancel)?;
                }
                0x9b => duration = Some(self.reader.unsigned(item)?),
                0x75a2 => padding = self.reader.signed(item)?,
                0xfb => {
                    self.reader.signed(item)?;
                    reference = true;
                }
                0xa4 => return Err(Error::Unsupported("블록별 Matroska 코덱 설정 변경")),
                _ => (),
            }
            metadata::skip(&mut self.reader, item)?;
        }
        if !seen_block {
            return Err(Error::Invalid("블록 그룹에 블록이 없습니다."));
        }
        if loaded {
            self.queue_block(parent.header, duration, false, Some(!reference), padding)?;
        }
        Ok(())
    }

    // 명시된 레이스 길이는 정밀 분배하고 길이 미기록 오디오는 코덱이 계산하도록 보존합니다.
    fn queue_block(
        &mut self,
        header: u64,
        duration: Option<u64>,
        simple: bool,
        keyframe: Option<bool>,
        padding: i64,
    ) -> Result<()> {
        let block = block::parse(&self.block, simple)?;
        let cluster = self
            .cluster
            .as_ref()
            .ok_or(Error::Invalid("블록의 클러스터가 없습니다."))?;
        let timestamp = cluster
            .timestamp
            .ok_or(Error::Invalid("클러스터 시각이 없습니다."))? as i128
            + block.relative as i128;
        let track = &self.header.track;
        let base = timestamp
            .checked_mul(self.header.scale as i128)
            .and_then(|value| value.checked_add(track.offset as i128))
            .and_then(|value| value.checked_sub(track.codec_delay as i128))
            .ok_or(Error::Limit)?;
        let count = block.frames.len() as i128;
        let length = match duration {
            Some(value) => value as i128 * self.header.scale as i128,
            None if track.default_duration > 0 => track.default_duration as i128 * count,
            None if track.kind == 2 => 0,
            None => return Err(Error::Unsupported("프레임 길이가 없는 Matroska 블록")),
        };
        if length < 0 || (length == 0 && (track.kind != 2 || duration.is_some())) {
            return Err(Error::Invalid("블록 길이가 0입니다."));
        }
        let keyframe = keyframe.unwrap_or(block.keyframe);
        for (index, range) in block.frames.into_iter().enumerate() {
            let begin = base + length * index as i128 / count;
            let end = base + length * (index + 1) as i128 / count;
            let packet = Packet {
                presentation_ticks: i64::try_from(begin / 100).map_err(|_| Error::Limit)?,
                duration_ticks: i64::try_from(end / 100 - begin / 100).map_err(|_| Error::Limit)?,
                keyframe,
                visible: block.visible,
                discard_padding_ns: if (padding < 0 && index == 0)
                    || (padding > 0 && index + 1 == count as usize)
                {
                    padding
                } else {
                    0
                },
                position: PacketPosition {
                    cluster: cluster.element,
                    timestamp: cluster.timestamp.unwrap(),
                    block: header,
                    lace: index,
                    track: track.number,
                },
            };
            if track.kind == 1 && index == 0 && keyframe && self.learned.len() < 1_000_000 {
                self.learned
                    .entry(packet.presentation_ticks)
                    .or_insert(Cue {
                        timestamp: packet.presentation_ticks,
                        cluster: cluster.element.header,
                        relative: Some(header - cluster.element.data),
                    });
            }
            self.pending.push_back(Pending { range, packet });
        }
        Ok(())
    }
}

// 미지정 길이 클러스터의 종료를 알려 주는 구간 자식 요소인지 확인합니다.
fn top_level(id: u32) -> bool {
    [
        SEEK_HEAD, INFO, TRACKS, CUES, CLUSTER, 0x1941a469, 0x1043a770, 0x1254c367,
    ]
    .contains(&id)
}
// 유효한 양수 비율을 약분하여 Windows 미디어 속성 범위에 맞춥니다.
fn ratio(mut a: u64, mut b: u64) -> Result<(u32, u32)> {
    if a == 0 || b == 0 {
        return Err(Error::Unsupported("프레임률·픽셀 비율 정보가 없습니다."));
    }
    let (numerator, denominator) = (a, b);
    while b != 0 {
        (a, b) = (b, a % b);
    }
    Ok((
        u32::try_from(numerator / a).map_err(|_| Error::Limit)?,
        u32::try_from(denominator / a).map_err(|_| Error::Limit)?,
    ))
}

#[cfg(test)]
mod tests;
