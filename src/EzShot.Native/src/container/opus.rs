use super::{Error, Result, check_cancel};
use std::fs::File;
use std::io::{BufReader, Read, Seek, SeekFrom};
use std::path::Path;
use std::sync::atomic::AtomicBool;

const MAX_PACKET: usize = 16 * 1024 * 1024;
const MAX_PACKETS: usize = 2_000_000;
const CRC_TABLE: [u32; 256] = crc_table();

pub struct Packet {
    pub start: u64,
    pub frames: u32,
    spans: Vec<(u64, usize)>,
}

pub struct SeekPage {
    pub end: u64,
    pub packet: usize,
}

pub struct OpusReader {
    file: BufReader<File>,
    position: Option<u64>,
    pub channels: u32,
    pub skip: u64,
    pub total: u64,
    pub gain: f32,
    pub packets: Vec<Packet>,
    pub pages: Vec<SeekPage>,
    pub needs_history: bool,
}

impl OpusReader {
    // 단일 모노·스테레오 Opus의 페이지 검증과 패킷 색인·시작 및 끝 패딩을 읽습니다.
    pub fn open(path: &Path, cancel: &AtomicBool) -> Result<Option<Self>> {
        check_cancel(cancel)?;
        let mut file = BufReader::with_capacity(64 * 1024, File::open(path)?);
        let size = file.get_ref().metadata()?.len();
        let mut signature = [0; 4];
        if size < 4 {
            return Ok(None);
        }
        file.read_exact(&mut signature)?;
        if &signature != b"OggS" {
            return Ok(None);
        }
        file.seek(SeekFrom::Start(0))?;
        let mut offset = 0;
        let mut serial = None;
        let mut sequence = 0u32;
        let mut phase = 0usize;
        let mut pending = Vec::new();
        let mut spans = Vec::new();
        let mut packets = Vec::new();
        let mut pages = Vec::new();
        let mut channels = 0;
        let mut skip = 0;
        let mut gain = 1.0;
        let mut needs_history = false;
        let mut decoded = 0u64;
        let mut origin = None;
        let mut end = None;
        while offset < size {
            check_cancel(cancel)?;
            let mut header = [0u8; 27];
            file.read_exact(&mut header)?;
            if &header[..4] != b"OggS" || header[4] != 0 || header[5] & !7 != 0 {
                return Err(Error::Invalid("Ogg 페이지 머리"));
            }
            let flags = header[5];
            let page_serial = u32::from_le_bytes(header[14..18].try_into().unwrap());
            if serial.is_some_and(|value| value != page_serial) || end.is_some() {
                // 다중 논리 스트림은 기존 운영체제 경로가 전체 파일을 처리합니다.
                return Ok(None);
            }
            if u32::from_le_bytes(header[18..22].try_into().unwrap()) != sequence
                || (offset == 0) != (flags & 2 != 0)
                || (flags & 1 != 0) != !pending.is_empty()
            {
                return Err(Error::Invalid("Ogg 순서 또는 이어진 패킷"));
            }
            serial = Some(page_serial);
            sequence = sequence.wrapping_add(1);
            let mut lacing = vec![0; header[26] as usize];
            file.read_exact(&mut lacing)?;
            let length: usize = lacing.iter().map(|v| usize::from(*v)).sum();
            let body_start = offset + 27 + lacing.len() as u64;
            if body_start + length as u64 > size {
                return Err(Error::Invalid("잘린 Ogg 페이지"));
            }
            let mut body = vec![0; length];
            file.read_exact(&mut body)?;
            if phase == 0 && !body.starts_with(b"OpusHead") {
                return Ok(None);
            }
            let stored = u32::from_le_bytes(header[22..26].try_into().unwrap());
            header[22..26].fill(0);
            if crc(crc(crc(0, &header), &lacing), &body) != stored {
                return Err(Error::Invalid("Ogg 검사 합계"));
            }
            let granule = i64::from_le_bytes(header[6..14].try_into().unwrap());
            let before = decoded;
            let first_packet = packets.len();
            let mut cursor = 0;
            let mut completed = false;
            for (index, &lace) in lacing.iter().enumerate() {
                let count = usize::from(lace);
                if pending.len() + count > MAX_PACKET {
                    return Err(Error::Limit);
                }
                pending.try_reserve(count).map_err(|_| Error::Limit)?;
                pending.extend_from_slice(&body[cursor..cursor + count]);
                if count != 0 {
                    add_span(&mut spans, body_start + cursor as u64, count)?;
                }
                cursor += count;
                if lace == 255 {
                    continue;
                }
                if phase == 0 {
                    if pending.len() < 19 || pending[8] > 15 || pending[8] == 0 {
                        return Err(Error::Invalid("Opus 식별 머리"));
                    }
                    channels = u32::from(pending[9]);
                    if channels == 0 {
                        return Err(Error::Invalid("Opus 채널 개수"));
                    }
                    if pending[18] != 0 {
                        return Ok(None);
                    }
                    if channels > 2
                        || (pending[8] == 1 && pending.len() != 19)
                        || index + 1 != lacing.len()
                        || granule != 0
                        || flags != 2
                    {
                        return Err(Error::Invalid("Opus 첫 페이지"));
                    }
                    skip = u64::from(u16::from_le_bytes(pending[10..12].try_into().unwrap()));
                    gain = 10f32.powf(
                        f32::from(i16::from_le_bytes(pending[16..18].try_into().unwrap()))
                            / (20.0 * 256.0),
                    );
                } else if phase == 1 {
                    validate_tags(&pending)?;
                    if index + 1 != lacing.len() || granule != 0 || flags & 4 != 0 {
                        return Err(Error::Invalid("Opus 설명 페이지"));
                    }
                } else {
                    let frames = packet_frames(&pending)?;
                    needs_history |= pending[0] & 128 == 0;
                    if packets.len() == MAX_PACKETS {
                        return Err(Error::Limit);
                    }
                    packets.try_reserve(1).map_err(|_| Error::Limit)?;
                    packets.push(Packet {
                        start: decoded,
                        frames,
                        spans: std::mem::take(&mut spans),
                    });
                    decoded += u64::from(frames);
                    completed = true;
                }
                phase += 1;
                pending.clear();
                spans.clear();
            }
            if offset == 0 && phase != 1 {
                return Err(Error::Invalid("완료되지 않은 Opus 식별 머리"));
            }
            if completed {
                pages.try_reserve(1).map_err(|_| Error::Limit)?;
                pages.push(SeekPage {
                    end: decoded,
                    packet: first_packet,
                });
                let granule =
                    u64::try_from(granule).map_err(|_| Error::Invalid("Opus 최종 표본 위치"))?;
                let initial = *origin.get_or_insert(granule.saturating_sub(decoded));
                if flags & 4 == 0 {
                    if granule != initial + decoded {
                        return Err(Error::Invalid("Opus 누락 표본 구간"));
                    }
                } else {
                    let last = granule
                        .checked_sub(initial)
                        .ok_or(Error::Invalid("Opus 끝 위치"))?;
                    if last < before || last > decoded || last < skip || !pending.is_empty() {
                        return Err(Error::Invalid("Opus 마지막 패딩"));
                    }
                    end = Some(last);
                }
            } else if flags & 4 != 0 || (phase > 1 && !pending.is_empty() && granule != -1) {
                return Err(Error::Invalid("Opus 미완료 페이지"));
            }
            offset = body_start + length as u64;
        }
        let total = end.ok_or(Error::Invalid("Opus 종료 페이지 없음"))? - skip;
        Ok(Some(Self {
            file,
            position: Some(offset),
            channels,
            skip,
            total,
            gain,
            packets,
            pages,
            needs_history,
        }))
    }

    // 색인된 파일 범위만 재사용 버퍼에 읽고 오류 뒤 파일 위치를 다시 확인합니다.
    pub fn read(&mut self, index: usize, output: &mut Vec<u8>, cancel: &AtomicBool) -> Result<()> {
        check_cancel(cancel)?;
        let packet = self
            .packets
            .get(index)
            .ok_or(Error::Invalid("Opus 패킷 번호"))?;
        let length: usize = packet.spans.iter().map(|v| v.1).sum();
        output.clear();
        output.try_reserve(length).map_err(|_| Error::Limit)?;
        output.resize(length, 0);
        let mut cursor = 0;
        for &(offset, count) in &packet.spans {
            check_cancel(cancel)?;
            match self.position.take() {
                Some(position) => self.file.seek_relative(offset as i64 - position as i64)?,
                None => {
                    self.file.seek(SeekFrom::Start(offset))?;
                }
            }
            self.file.read_exact(&mut output[cursor..cursor + count])?;
            self.position = Some(offset + count as u64);
            cursor += count;
        }
        check_cancel(cancel)
    }
}

// 같은 페이지 안의 연속된 패킷 조각을 합쳐 색인과 읽기 호출을 줄입니다.
fn add_span(spans: &mut Vec<(u64, usize)>, offset: u64, length: usize) -> Result<()> {
    if let Some(last) = spans.last_mut()
        && last.0 + last.1 as u64 == offset
    {
        last.1 += length;
        return Ok(());
    }
    spans.try_reserve(1).map_err(|_| Error::Limit)?;
    spans.push((offset, length));
    Ok(())
}

// TOC의 모드·프레임 개수로 48kHz 기준 패킷 길이를 검사합니다.
pub fn packet_frames(packet: &[u8]) -> Result<u32> {
    let toc = *packet.first().ok_or(Error::Invalid("빈 Opus 패킷"))?;
    let one = if toc & 128 != 0 {
        120 << ((toc >> 3) & 3)
    } else if toc & 96 == 96 {
        if toc & 8 == 0 { 480 } else { 960 }
    } else {
        [480, 960, 1920, 2880][((toc >> 3) & 3) as usize]
    };
    let count = match toc & 3 {
        0 => 1,
        1 | 2 => 2,
        _ => u32::from(
            *packet
                .get(1)
                .ok_or(Error::Invalid("Opus 프레임 개수 없음"))?
                & 63,
        ),
    };
    let total = one * count;
    if count == 0 || count > 48 || total > 5760 {
        return Err(Error::Invalid("Opus 패킷 시간"));
    }
    Ok(total)
}

// 설명 머리의 각 문자열 길이를 검증하며 임의 메타데이터를 실행하지 않습니다.
fn validate_tags(bytes: &[u8]) -> Result<()> {
    if bytes.len() < 16 || &bytes[..8] != b"OpusTags" {
        return Err(Error::Invalid("Opus 설명 머리"));
    }
    let vendor = u32::from_le_bytes(bytes[8..12].try_into().unwrap()) as usize;
    let mut cursor = 12usize.checked_add(vendor).ok_or(Error::Limit)?;
    let count_bytes = bytes
        .get(cursor..cursor + 4)
        .ok_or(Error::Invalid("Opus 설명 공급자"))?;
    let count = u32::from_le_bytes(count_bytes.try_into().unwrap()) as usize;
    cursor += 4;
    if count > (bytes.len() - cursor) / 4 {
        return Err(Error::Invalid("Opus 설명 개수"));
    }
    for _ in 0..count {
        let value = bytes
            .get(cursor..cursor + 4)
            .ok_or(Error::Invalid("Opus 설명 길이"))?;
        cursor += 4 + u32::from_le_bytes(value.try_into().unwrap()) as usize;
        if cursor > bytes.len() {
            return Err(Error::Invalid("잘린 Opus 설명"));
        }
    }
    Ok(())
}

// Ogg 표준 다항식의 검사 합계 표를 컴파일 시 한 번 만듭니다.
const fn crc_table() -> [u32; 256] {
    let mut table = [0; 256];
    let mut i = 0;
    while i < 256 {
        let mut value = (i as u32) << 24;
        let mut bit = 0;
        while bit < 8 {
            value = if value & 0x80000000 != 0 {
                (value << 1) ^ 0x04c11db7
            } else {
                value << 1
            };
            bit += 1;
        }
        table[i] = value;
        i += 1;
    }
    table
}

// 페이지의 머리·분할표·본문을 같은 검사 합계로 누적합니다.
fn crc(mut value: u32, bytes: &[u8]) -> u32 {
    for &byte in bytes {
        value = (value << 8) ^ CRC_TABLE[((value >> 24) as u8 ^ byte) as usize];
    }
    value
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    use std::sync::atomic::{AtomicU64, Ordering};
    static NEXT: AtomicU64 = AtomicU64::new(0);

    pub struct Fixture(pub std::path::PathBuf);
    impl Fixture {
        // 외부 인코더 없이 독립 표본 파일을 만들어 병렬 시험의 경로 충돌을 피합니다.
        pub fn new(bytes: &[u8]) -> Self {
            let path = std::env::temp_dir().join(format!(
                "ezshot-opus-{}-{}.opus",
                std::process::id(),
                NEXT.fetch_add(1, Ordering::Relaxed)
            ));
            std::fs::write(&path, bytes).unwrap();
            Self(path)
        }
    }
    impl Drop for Fixture {
        // 시험이 사용한 원본만 해제·삭제합니다.
        fn drop(&mut self) {
            let _ = std::fs::remove_file(&self.0);
        }
    }

    // 표준 검사 합계와 패킷 분할 정보를 가진 Ogg 페이지를 만듭니다.
    fn page(sequence: u32, flags: u8, granule: i64, lace: &[u8], body: &[u8]) -> Vec<u8> {
        assert_eq!(
            lace.iter().map(|v| usize::from(*v)).sum::<usize>(),
            body.len()
        );
        let mut bytes = vec![0; 27];
        bytes[..4].copy_from_slice(b"OggS");
        bytes[5] = flags;
        bytes[6..14].copy_from_slice(&granule.to_le_bytes());
        bytes[14..18].copy_from_slice(&1u32.to_le_bytes());
        bytes[18..22].copy_from_slice(&sequence.to_le_bytes());
        bytes[26] = lace.len() as u8;
        bytes.extend_from_slice(lace);
        bytes.extend_from_slice(body);
        let checksum = crc(0, &bytes);
        bytes[22..26].copy_from_slice(&checksum.to_le_bytes());
        bytes
    }

    // 선행 패딩과 마지막 패딩·페이지 간 설명 패킷을 포함하는 무음 원본을 만듭니다.
    pub fn silence(channels: u8, skip: u16, end: i64, gain: i16, origin: i64) -> Vec<u8> {
        let mut head = b"OpusHead\x01\x02\0\0\x80\xbb\0\0\0\0\0".to_vec();
        head[9] = channels;
        head[10..12].copy_from_slice(&skip.to_le_bytes());
        head[16..18].copy_from_slice(&gain.to_le_bytes());
        let mut bytes = page(0, 2, 0, &[19], &head);
        let mut tags = b"OpusTags".to_vec();
        tags.extend_from_slice(&300u32.to_le_bytes());
        tags.extend_from_slice(&[b'x'; 300]);
        tags.extend_from_slice(&0u32.to_le_bytes());
        bytes.extend(page(1, 0, -1, &[255], &tags[..255]));
        bytes.extend(page(2, 1, 0, &[61], &tags[255..]));
        bytes.extend(page(
            3,
            0,
            origin + 9600,
            &[3; 10],
            &[0xf8, 0xff, 0xfe].repeat(10),
        ));
        bytes.extend(page(
            4,
            4,
            origin + end,
            &[3; 21],
            &[0xf8, 0xff, 0xfe].repeat(21),
        ));
        bytes
    }

    // 채널·시작 위치·끝 길이·음량 및 페이지를 넘는 설명을 검증합니다.
    #[test]
    fn opus_index_padding_and_gain() {
        let cancel = AtomicBool::new(false);
        for channels in [1, 2] {
            for origin in [0, 700_000] {
                let fixture = Fixture::new(&silence(channels, 312, 29112, 1536, origin));
                let mut reader = OpusReader::open(&fixture.0, &cancel).unwrap().unwrap();
                assert_eq!(reader.total, 28800);
                assert_eq!(reader.skip, 312);
                assert_eq!(reader.channels, u32::from(channels));
                assert!((reader.gain - 1.9952623).abs() < 0.000001);
                let mut bytes = Vec::new();
                for index in [30, 0, 9, 10] {
                    reader.read(index, &mut bytes, &cancel).unwrap();
                    assert_eq!(bytes, [0xf8, 0xff, 0xfe]);
                    assert_eq!(reader.packets[index].start, index as u64 * 960);
                }
            }
        }
    }

    // 검사 합계·순서·마지막 표본·잘린 파일 손상을 성공으로 바꾸지 않습니다.
    #[test]
    fn opus_rejects_corruption_and_cancellation() {
        let cancel = AtomicBool::new(false);
        let original = silence(2, 312, 29112, 0, 0);
        let mut bad_crc = original.clone();
        *bad_crc.last_mut().unwrap() ^= 1;
        for bytes in [
            bad_crc,
            original[..original.len() - 1].to_vec(),
            silence(2, 312, 30000, 0, 0),
            silence(2, 312, 9000, 0, 0),
        ] {
            let fixture = Fixture::new(&bytes);
            assert!(OpusReader::open(&fixture.0, &cancel).is_err());
        }
        let fixture = Fixture::new(&original);
        assert!(matches!(
            OpusReader::open(&fixture.0, &AtomicBool::new(true)),
            Err(Error::Cancelled)
        ));
    }

    // 패킷 머리의 전체 모드와 120ms 상한·잘못된 개수를 검사합니다.
    #[test]
    fn opus_packet_duration_limits() {
        for config in 0..32 {
            let toc = config << 3;
            let expected = if config < 12 {
                [480, 960, 1920, 2880][(config % 4) as usize]
            } else if config < 16 {
                [480, 960][(config % 2) as usize]
            } else {
                [120, 240, 480, 960][(config % 4) as usize]
            };
            assert_eq!(packet_frames(&[toc]).unwrap(), expected);
        }
        assert_eq!(packet_frames(&[0x83, 48]).unwrap(), 5760);
        for packet in [&[][..], &[3], &[3, 0], &[0x83, 49], &[0xfb, 7]] {
            assert!(packet_frames(packet).is_err());
        }
    }
}
