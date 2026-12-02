use super::{Error, Result, check_cancel};
use std::fs::File;
use std::io::{BufReader, Read, Seek, SeekFrom};
use std::path::Path;
use std::sync::atomic::AtomicBool;

#[derive(Clone, Copy, Debug)]
pub struct Header {
    pub rate: u32,
    pub channels: u32,
    pub samples: u32,
    pub length: usize,
    side: usize,
    crc: usize,
    version: u32,
}
impl Header {
    // MPEG Layer III 헤더의 버전·비트율·표본률로 경계가 정해진 프레임 크기를 계산합니다.
    fn parse(bytes: [u8; 4]) -> Result<Self> {
        let bits = u32::from_be_bytes(bytes);
        let version = (bits >> 19) & 3;
        if bits >> 21 != 0x7ff || version == 1 || (bits >> 17) & 3 != 1 || (bits >> 10) & 3 == 3 {
            return Err(Error::Invalid("MP3 프레임 헤더"));
        }
        let index = ((bits >> 12) & 15) as usize;
        if index == 0 {
            return Err(Error::Unsupported("MP3 자유 비트율"));
        }
        if index == 15 {
            return Err(Error::Invalid("MP3 비트율"));
        }
        let rates = if version == 3 {
            [
                0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320,
            ]
        } else {
            [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160]
        };
        let rate = [44100, 48000, 32000][((bits >> 10) & 3) as usize]
            / if version == 3 {
                1
            } else if version == 2 {
                2
            } else {
                4
            };
        let channels = if (bits >> 6) & 3 == 3 { 1 } else { 2 };
        let samples = if version == 3 { 1152 } else { 576 };
        let length = (samples / 8 * rates[index] * 1000 / rate + ((bits >> 9) & 1)) as usize;
        let side = match (version == 3, channels) {
            (true, 1) => 17,
            (true, _) => 32,
            (false, 1) => 9,
            _ => 17,
        };
        let crc = if bits & 0x10000 == 0 { 2 } else { 0 };
        if length < 4 + crc + side {
            return Err(Error::Invalid("MP3 프레임 길이"));
        }
        Ok(Self {
            rate,
            channels,
            samples,
            length,
            side,
            crc,
            version,
        })
    }
}

#[derive(Clone, Copy, Debug)]
pub struct Frame {
    offset: u64,
    length: u32,
    pub reservoir: u16,
    pub main_bytes: u16,
}
pub struct Mp3Reader {
    file: BufReader<File>,
    position: Option<u64>,
    pub header: Header,
    pub frames: Vec<Frame>,
    pub delay: Option<u32>,
    pub padding: u32,
}
impl Mp3Reader {
    // ID3·Xing 정보를 읽고 압축 프레임 위치만 색인하여 전체 오디오 복사를 피합니다.
    pub fn open(path: &Path, cancel: &AtomicBool) -> Result<Option<Self>> {
        check_cancel(cancel)?;
        let mut file = BufReader::with_capacity(64 * 1024, File::open(path)?);
        let mut end = file.get_ref().metadata()?.len();
        if end < 4 {
            return Ok(None);
        }
        let mut first = [0; 4];
        file.read_exact(&mut first)?;
        let mut offset = 0;
        if &first[..3] == b"ID3" {
            if end < 10 {
                return Err(Error::Invalid("잘린 ID3 헤더"));
            }
            file.seek(SeekFrom::Start(0))?;
            let mut tag = [0; 10];
            file.read_exact(&mut tag)?;
            if !(2..=4).contains(&tag[3]) || tag[6..].iter().any(|&b| b > 127) {
                return Err(Error::Invalid("ID3 크기"));
            }
            offset = 10
                + tag[6..]
                    .iter()
                    .fold(0u64, |size, &b| (size << 7) | u64::from(b));
            if tag[3] == 4 && tag[5] & 16 != 0 {
                offset += 10;
            }
            if offset + 4 > end {
                return Err(Error::Invalid("ID3 뒤 MP3 프레임이 없습니다."));
            }
            file.seek(SeekFrom::Start(offset))?;
            file.read_exact(&mut first)?;
        }
        let header = match Header::parse(first) {
            Ok(header) => header,
            Err(Error::Unsupported(_)) => return Ok(None),
            Err(_) => return Ok(None),
        };
        if end >= 128 {
            file.seek(SeekFrom::Start(end - 128))?;
            let mut tag = [0; 3];
            file.read_exact(&mut tag)?;
            if &tag == b"TAG" {
                end -= 128;
            }
        }
        if end >= 32 {
            file.seek(SeekFrom::Start(end - 32))?;
            let mut footer = [0; 32];
            file.read_exact(&mut footer)?;
            if &footer[..8] == b"APETAGEX" {
                let version = u32::from_le_bytes(footer[8..12].try_into().unwrap());
                let size = u64::from(u32::from_le_bytes(footer[12..16].try_into().unwrap()));
                let flags = u32::from_le_bytes(footer[20..24].try_into().unwrap());
                if !matches!(version, 1000 | 2000)
                    || size < 32
                    || size > end.saturating_sub(offset)
                    || flags & 0x2000_0000 != 0
                {
                    return Err(Error::Invalid("APE 꼬리 태그 크기"));
                }
                end -= size;
                if flags & 0x8000_0000 != 0 {
                    if end < offset + 32 {
                        return Err(Error::Invalid("잘린 APE 머리 태그"));
                    }
                    file.seek(SeekFrom::Start(end - 32))?;
                    let mut tag = [0; 8];
                    file.read_exact(&mut tag)?;
                    if &tag != b"APETAGEX" {
                        return Err(Error::Invalid("APE 머리 태그 누락"));
                    }
                    end -= 32;
                }
            }
        }
        let mut frames = Vec::new();
        let mut delay = None;
        let mut padding = 0;
        let mut declared = None;
        let mut packet = Vec::new();
        let mut first_frame = true;
        file.seek(SeekFrom::Start(offset))?;
        while offset < end {
            check_cancel(cancel)?;
            if frames.len() >= 2_000_000 {
                return Err(Error::Limit);
            }
            if offset + 4 > end {
                return Err(Error::Invalid("잘린 MP3 마지막 헤더"));
            }
            file.read_exact(&mut first)?;
            let current = Header::parse(first)?;
            if current.rate != header.rate
                || current.channels != header.channels
                || current.version != header.version
            {
                return Err(Error::Unsupported("MP3 도중 표본 형식 변경"));
            }
            if offset + current.length as u64 > end {
                return Err(Error::Invalid("잘린 MP3 프레임"));
            }
            packet.resize(current.length, 0);
            packet[..4].copy_from_slice(&first);
            file.read_exact(&mut packet[4..])?;
            let tag = if first_frame {
                xing(&packet, current)?
            } else {
                None
            };
            first_frame = false;
            if let Some((count, gapless)) = tag {
                declared = count;
                if let Some((start, tail)) = gapless {
                    delay = Some(start);
                    padding = tail;
                }
            } else {
                let side = 4 + current.crc;
                let reservoir = if current.version == 3 {
                    u16::from(packet[side]) * 2 + u16::from(packet[side + 1] >> 7)
                } else {
                    u16::from(packet[side])
                };
                frames.try_reserve(1).map_err(|_| Error::Limit)?;
                frames.push(Frame {
                    offset,
                    length: current.length as u32,
                    reservoir,
                    main_bytes: (current.length - side - current.side) as u16,
                });
            }
            offset += current.length as u64;
        }
        if frames.is_empty() || declared.is_some_and(|count| count as usize != frames.len()) {
            return Err(Error::Invalid("MP3 프레임 개수"));
        }
        let total = frames.len() as u64 * u64::from(header.samples);
        if delay.is_some_and(|start| u64::from(start) + u64::from(padding) > total) {
            return Err(Error::Invalid("MP3 지연·패딩 길이"));
        }
        Ok(Some(Self {
            file,
            position: Some(end),
            header,
            frames,
            delay,
            padding,
        }))
    }

    // 순차 읽기와 버퍼 안 탐색은 기존 읽기 버퍼를 유지하고 실패 시 위치를 다시 확인합니다.
    pub fn read(&mut self, index: usize, output: &mut Vec<u8>, cancel: &AtomicBool) -> Result<()> {
        check_cancel(cancel)?;
        let frame = self
            .frames
            .get(index)
            .ok_or(Error::Invalid("MP3 프레임 번호"))?;
        output.resize(frame.length as usize, 0);
        if let Some(position) = self.position.take() {
            let delta = i64::try_from(i128::from(frame.offset) - i128::from(position))
                .map_err(|_| Error::Limit)?;
            self.file.seek_relative(delta)?;
        } else {
            self.file.seek(SeekFrom::Start(frame.offset))?;
        }
        self.file.read_exact(output)?;
        self.position = Some(frame.offset + u64::from(frame.length));
        check_cancel(cancel)
    }
}

type Xing = (Option<u32>, Option<(u32, u32)>);
// Xing의 선택 필드 뒤 인코더 지연·패딩을 읽고 메타데이터 프레임을 음원과 구분합니다.
fn xing(packet: &[u8], header: Header) -> Result<Option<Xing>> {
    let start = 4 + header.side;
    if packet
        .get(start..start + 4)
        .is_none_or(|tag| tag != b"Xing" && tag != b"Info")
    {
        return Ok(None);
    }
    let flags = u32::from_be_bytes(
        packet
            .get(start + 4..start + 8)
            .ok_or(Error::Invalid("잘린 Xing 정보"))?
            .try_into()
            .unwrap(),
    );
    if flags & !15 != 0 {
        return Err(Error::Unsupported("Xing 확장 플래그"));
    }
    let mut cursor = start + 8;
    let mut count = None;
    for (bit, size) in [(1, 4), (2, 4), (4, 100), (8, 4)] {
        if flags & bit != 0 {
            let bytes = packet
                .get(cursor..cursor + size)
                .ok_or(Error::Invalid("잘린 Xing 필드"))?;
            if bit == 1 {
                count = Some(u32::from_be_bytes(bytes.try_into().unwrap()));
            }
            cursor += size;
        }
    }
    let encoder = packet.get(cursor..cursor + 24);
    let gapless = encoder
        .filter(|v| {
            [b"LAME", b"Lavc", b"Lavf"]
                .iter()
                .any(|tag| v.starts_with(*tag))
        })
        .map(|v| {
            (
                u32::from(v[21]) * 16 + u32::from(v[22] >> 4),
                u32::from(v[22] & 15) * 256 + u32::from(v[23]),
            )
        });
    Ok(Some((count, gapless)))
}
