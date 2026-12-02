use crate::{INVALID, audio_dsp::wave_write::io_code};
use std::fs::{File, OpenOptions};
use std::io::{Seek, SeekFrom, Write};
use std::path::Path;

const SCALE: i64 = 10_000;

pub(super) struct Mkv {
    file: File,
    segment: u64,
    duration_at: u64,
    seek_at: u64,
    info: u64,
    tracks: u64,
    cluster: Option<(u64, i64)>,
    cues: Vec<(u64, u64)>,
    end: i64,
    frames: u64,
    finished: bool,
    finalizing: bool,
    valid_end: u64,
    packet: Vec<u8>,
}

// EBML 요소 식별자와 유한 길이를 가장 짧은 유효 표현으로 기록합니다.
fn element(id: u32, body: &[u8], out: &mut Vec<u8>) -> Result<(), i32> {
    let bytes = id.to_be_bytes();
    out.extend_from_slice(&bytes[(id.leading_zeros() / 8) as usize..]);
    out.extend_from_slice(&size(body.len() as u64, None)?);
    out.extend_from_slice(body);
    Ok(())
}

// 미정 길이 예약값을 피하고 지정한 바이트 폭의 EBML 길이를 생성합니다.
fn size(value: u64, width: Option<usize>) -> Result<Vec<u8>, i32> {
    let width = width
        .or_else(|| (1..=8).find(|&n| value < (1u64 << (n * 7)) - 1))
        .ok_or(INVALID)?;
    if !(1..=8).contains(&width) || value >= (1u64 << (width * 7)) - 1 {
        return Err(INVALID);
    }
    let encoded = value | (1u64 << (width * 7));
    Ok(encoded.to_be_bytes()[8 - width..].to_vec())
}

// 부호 없는 EBML 정수 요소를 기록합니다.
fn number(id: u32, value: u64, out: &mut Vec<u8>) -> Result<(), i32> {
    let width = (8 - value.leading_zeros() as usize / 8).max(1);
    element(id, &value.to_be_bytes()[8 - width..], out)
}

// Annex B 시작 코드를 찾아 NAL 단위를 분리하며 잘린 패킷과 과도한 크기를 거절합니다.
fn nals(input: &[u8]) -> Result<Vec<&[u8]>, i32> {
    if input.len() > 64 * 1024 * 1024 {
        return Err(INVALID);
    }
    let mut result = Vec::new();
    let mut start = None;
    let mut zeros = 0;
    for (index, &byte) in input.iter().enumerate() {
        if byte == 1 && zeros >= 2 {
            if let Some(from) = start {
                let end = index - zeros;
                if end <= from {
                    return Err(INVALID);
                }
                if result.len() >= 65536 {
                    return Err(INVALID);
                }
                result.push(&input[from..end]);
            } else if input[..index - zeros].iter().any(|&b| b != 0) {
                return Err(INVALID);
            }
            start = Some(index + 1);
        }
        zeros = if byte == 0 { zeros + 1 } else { 0 };
    }
    let start = start.ok_or(INVALID)?;
    let end = input.len() - zeros;
    if start >= end {
        return Err(INVALID);
    }
    result.push(&input[start..end]);
    if result.len() > 65536 || result.iter().any(|n| n[0] & 0x80 != 0) {
        return Err(INVALID);
    }
    Ok(result)
}

// 인코더의 SPS·PPS를 Matroska AVC 초기화 형식으로 바꿉니다.
pub(super) fn configuration(annex: &[u8]) -> Result<Vec<u8>, i32> {
    let units = nals(annex)?;
    let sps: Vec<_> = units.iter().filter(|x| x[0] & 31 == 7).collect();
    let pps: Vec<_> = units.iter().filter(|x| x[0] & 31 == 8).collect();
    if sps.is_empty() || pps.is_empty() || sps.len() > 31 || pps.len() > 255 || sps[0].len() < 4 {
        return Err(INVALID);
    }
    let mut out = vec![
        1,
        sps[0][1],
        sps[0][2],
        sps[0][3],
        0xff,
        0xe0 | sps.len() as u8,
    ];
    for (index, group) in [&sps, &pps].into_iter().enumerate() {
        if index == 1 {
            out.push(pps.len() as u8);
        }
        for nal in group {
            let length = u16::try_from(nal.len()).map_err(|_| INVALID)?;
            out.extend_from_slice(&length.to_be_bytes());
            out.extend_from_slice(nal);
        }
    }
    // 녹음 입력은 NV12의 8비트 4:2:0이며 높은 프로필도 같은 형식을 사용합니다.
    if matches!(out[1], 100 | 110 | 122 | 144) {
        out.extend_from_slice(&[0xfd, 0xf8, 0xf8, 0]);
    }
    Ok(out)
}

impl Mkv {
    // 미정 길이 세그먼트와 고정 헤더를 만들어 중도 중단해도 이미 쓴 클러스터를 보존합니다.
    pub(super) fn create(
        path: &Path,
        width: u32,
        height: u32,
        fps: u32,
        config: &[u8],
    ) -> Result<Self, i32> {
        let mut header = Vec::new();
        for (id, value) in [(0x4286, 1), (0x42f7, 1), (0x42f2, 4), (0x42f3, 8)] {
            number(id, value, &mut header)?;
        }
        element(0x4282, b"matroska", &mut header)?;
        number(0x4287, 4, &mut header)?;
        number(0x4285, 2, &mut header)?;
        let mut bytes = Vec::new();
        element(0x1a45dfa3, &header, &mut bytes)?;
        bytes.extend_from_slice(&[
            0x18, 0x53, 0x80, 0x67, 0x01, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff,
        ]);
        let segment = bytes.len() as u64;
        let seek_at = segment;
        // 완료 시 SeekHead로 덮어쓸 수 있도록 같은 길이의 Void를 예약합니다.
        element(0xec, &[0; 253], &mut bytes)?;
        let info_at = bytes.len() as u64;
        let mut info = Vec::new();
        number(0x2ad7b1, 1_000_000, &mut info)?;
        element(0x4d80, b"EzShot", &mut info)?;
        element(0x5741, b"EzShot", &mut info)?;
        element(0x4489, &0f64.to_be_bytes(), &mut info)?;
        element(0x1549a966, &info, &mut bytes)?;
        let duration_at = bytes.len() as u64 - 8;
        let tracks_at = bytes.len() as u64;
        let mut track = Vec::new();
        number(0xd7, 1, &mut track)?;
        number(0x73c5, 1, &mut track)?;
        number(0x83, 1, &mut track)?;
        number(0x9c, 0, &mut track)?;
        number(
            0x23e383,
            (1_000_000_000 + u64::from(fps) / 2) / u64::from(fps),
            &mut track,
        )?;
        element(0x86, b"V_MPEG4/ISO/AVC", &mut track)?;
        element(0x63a2, config, &mut track)?;
        let mut video = Vec::new();
        number(0xb0, u64::from(width), &mut video)?;
        number(0xba, u64::from(height), &mut video)?;
        element(0xe0, &video, &mut track)?;
        let mut tracks = Vec::new();
        element(0xae, &track, &mut tracks)?;
        element(0x1654ae6b, &tracks, &mut bytes)?;
        let mut file = OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(path)
            .map_err(io_code)?;
        file.write_all(&bytes).map_err(io_code)?;
        Ok(Self {
            file,
            segment,
            duration_at,
            seek_at,
            info: info_at - segment,
            tracks: tracks_at - segment,
            cluster: None,
            cues: Vec::new(),
            end: 0,
            frames: 0,
            finished: false,
            finalizing: false,
            valid_end: bytes.len() as u64,
            packet: Vec::new(),
        })
    }

    // 실제 출력된 프레임 수를 준비 판정에 사용합니다.
    pub(super) fn frames(&self) -> u64 {
        self.frames
    }

    // 직전 클러스터 길이를 확정하며 파일 끝의 쓰기 위치를 복원합니다.
    fn close_cluster(&mut self) -> Result<(), i32> {
        if let Some((at, _)) = self.cluster.take() {
            let end = self.file.stream_position().map_err(io_code)?;
            self.file.seek(SeekFrom::Start(at + 4)).map_err(io_code)?;
            self.file
                .write_all(&size(end - at - 12, Some(8))?)
                .map_err(io_code)?;
            self.file.seek(SeekFrom::Start(end)).map_err(io_code)?;
        }
        Ok(())
    }

    // 압축 패킷을 디코딩 순서대로 기록하고 PTS 및 키프레임 인덱스를 보존합니다.
    pub(super) fn write(
        &mut self,
        annex: &[u8],
        pts: i64,
        duration: i64,
        key: bool,
    ) -> Result<(), i32> {
        if self.finished || self.finalizing || pts < 0 || duration <= 0 {
            return Err(INVALID);
        }
        let time = pts.checked_add(SCALE / 2).ok_or(INVALID)? / SCALE;
        let units = nals(annex)?;
        let key = key || units.iter().any(|unit| unit[0] & 31 == 5);
        let new_cluster = self.cluster.is_none_or(|(_, base)| {
            key || !(i16::MIN as i64..=i16::MAX as i64).contains(&(time - base))
        });
        if new_cluster {
            self.close_cluster()?;
            let at = self.file.stream_position().map_err(io_code)?;
            self.file
                .write_all(&[
                    0x1f, 0x43, 0xb6, 0x75, 0x01, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff,
                ])
                .map_err(io_code)?;
            let mut stamp = Vec::new();
            number(0xe7, time as u64, &mut stamp)?;
            self.file.write_all(&stamp).map_err(io_code)?;
            self.valid_end = self.file.stream_position().map_err(io_code)?;
            self.cluster = Some((at, time));
            if key {
                if self.cues.len() >= 2_000_000 {
                    return Err(INVALID);
                }
                self.cues.push((time as u64, at - self.segment));
            }
        }
        let base = self.cluster.ok_or(INVALID)?.1;
        self.packet.clear();
        self.packet.push(0x81);
        self.packet
            .extend_from_slice(&((time - base) as i16).to_be_bytes());
        self.packet.push(if key { 0x80 } else { 0 });
        for unit in units {
            self.packet
                .extend_from_slice(&(unit.len() as u32).to_be_bytes());
            self.packet.extend_from_slice(unit);
        }
        self.file.write_all(&[0xa3]).map_err(io_code)?;
        self.file
            .write_all(&size(self.packet.len() as u64, None)?)
            .map_err(io_code)?;
        self.file.write_all(&self.packet).map_err(io_code)?;
        self.valid_end = self.file.stream_position().map_err(io_code)?;
        self.frames += 1;
        self.end = self.end.max(pts.checked_add(duration).ok_or(INVALID)?);
        Ok(())
    }

    // 실시간 캡처가 지연되더라도 마지막 화면의 유지 시간을 전체 녹화 길이에 포함합니다.
    pub(super) fn retain_until(&mut self, ticks: i64) -> Result<(), i32> {
        if ticks < 0 || self.finished || self.finalizing {
            return Err(INVALID);
        }
        self.end = self.end.max(ticks);
        Ok(())
    }

    // 전체 영상은 다시 쓰지 않고 길이·탐색 인덱스만 확정합니다.
    pub(super) fn finish(&mut self) -> Result<(), i32> {
        if self.finished {
            return Ok(());
        }
        if self.finalizing {
            return Err(INVALID);
        }
        self.finalizing = true;
        // 마지막 완전한 패킷 뒤에 쓰다가 실패한 바이트는 색인에 포함하지 않습니다.
        self.file.set_len(self.valid_end).map_err(io_code)?;
        self.file
            .seek(SeekFrom::Start(self.valid_end))
            .map_err(io_code)?;
        self.close_cluster()?;
        let cues_at = self.file.stream_position().map_err(io_code)?;
        let mut cues = Vec::new();
        for &(time, at) in &self.cues {
            let mut positions = Vec::new();
            number(0xf7, 1, &mut positions)?;
            number(0xf1, at, &mut positions)?;
            let mut point = Vec::new();
            number(0xb3, time, &mut point)?;
            element(0xb7, &positions, &mut point)?;
            element(0xbb, &point, &mut cues)?;
        }
        let mut encoded = Vec::new();
        element(0x1c53bb6b, &cues, &mut encoded)?;
        self.file.write_all(&encoded).map_err(io_code)?;
        let mut seek = Vec::new();
        for (id, at) in [
            (0x1549a966u32, self.info),
            (0x1654ae6b, self.tracks),
            (0x1c53bb6b, cues_at - self.segment),
        ] {
            let mut entry = Vec::new();
            element(0x53ab, &id.to_be_bytes(), &mut entry)?;
            number(0x53ac, at, &mut entry)?;
            element(0x4dbb, &entry, &mut seek)?;
        }
        let mut table = Vec::new();
        element(0x114d9b74, &seek, &mut table)?;
        let remaining = 256usize.checked_sub(table.len()).ok_or(INVALID)?;
        if remaining < 3 {
            return Err(INVALID);
        }
        table.push(0xec);
        table.extend_from_slice(&size((remaining - 3) as u64, Some(2))?);
        table.resize(256, 0);
        self.file
            .seek(SeekFrom::Start(self.seek_at))
            .map_err(io_code)?;
        self.file.write_all(&table).map_err(io_code)?;
        self.file
            .seek(SeekFrom::Start(self.duration_at))
            .map_err(io_code)?;
        self.file
            .write_all(&(self.end as f64 / SCALE as f64).to_be_bytes())
            .map_err(io_code)?;
        self.file.sync_all().map_err(io_code)?;
        self.finished = true;
        Ok(())
    }
}

impl Drop for Mkv {
    // 중도 실패에도 기록된 프레임은 지우지 않고 가능한 헤더·인덱스 확정을 수행합니다.
    fn drop(&mut self) {
        if !self.finalizing {
            let _ = self.finish();
        }
    }
}
