use super::{Error, Result};

pub(super) struct Cursor<'a> {
    bytes: &'a [u8],
    position: usize,
}
impl<'a> Cursor<'a> {
    // 한 상위 요소 안으로 읽기 범위를 제한합니다.
    pub(super) fn new(bytes: &'a [u8]) -> Self {
        Self { bytes, position: 0 }
    }
    // 필요한 바이트가 모두 존재할 때만 읽기 위치를 전진시킵니다.
    pub(super) fn take(&mut self, count: usize) -> Result<&'a [u8]> {
        let end = self.position.checked_add(count).ok_or(Error::Limit)?;
        let result = self
            .bytes
            .get(self.position..end)
            .ok_or(Error::Invalid("요소가 잘렸습니다."))?;
        self.position = end;
        Ok(result)
    }
    // 남은 범위를 복사 없이 제공합니다.
    pub(super) fn rest(&self) -> &'a [u8] {
        &self.bytes[self.position..]
    }
    // 8비트 정수를 읽습니다.
    pub(super) fn u8(&mut self) -> Result<u8> {
        Ok(self.take(1)?[0])
    }
    // 네트워크 순서의 16비트 정수를 읽습니다.
    pub(super) fn u16(&mut self) -> Result<u16> {
        Ok(u16::from_be_bytes(self.take(2)?.try_into().unwrap()))
    }
    // 네트워크 순서의 32비트 정수를 읽습니다.
    pub(super) fn u32(&mut self) -> Result<u32> {
        Ok(u32::from_be_bytes(self.take(4)?.try_into().unwrap()))
    }
    // 네트워크 순서의 64비트 정수를 읽습니다.
    pub(super) fn u64(&mut self) -> Result<u64> {
        Ok(u64::from_be_bytes(self.take(8)?.try_into().unwrap()))
    }
}

#[derive(Clone, Copy)]
pub(super) struct Atom<'a> {
    pub kind: [u8; 4],
    pub data: &'a [u8],
}
pub(super) struct Atoms<'a> {
    cursor: Cursor<'a>,
}
impl<'a> Atoms<'a> {
    // 상위 상자의 경계 안에서만 하위 상자를 순회합니다.
    pub(super) fn new(bytes: &'a [u8]) -> Self {
        Self {
            cursor: Cursor::new(bytes),
        }
    }
}
impl<'a> Iterator for Atoms<'a> {
    type Item = Result<Atom<'a>>;
    // 일반·확장 길이와 부모 끝까지의 상자를 검증하고 오류 시 순회를 종료합니다.
    fn next(&mut self) -> Option<Self::Item> {
        if self.cursor.rest().is_empty() {
            return None;
        }
        let available = self.cursor.rest().len();
        let result = (|| {
            let short = self.cursor.u32()?;
            let kind = self.cursor.take(4)?.try_into().unwrap();
            let (size, header) = match short {
                0 => (available as u64, 8),
                1 => (self.cursor.u64()?, 16),
                _ => (short as u64, 8),
            };
            if size < header || size > available as u64 {
                return Err(Error::Invalid("상자 길이가 부모 범위를 벗어났습니다."));
            }
            Ok(Atom {
                kind,
                data: self.cursor.take((size - header) as usize)?,
            })
        })();
        if result.is_err() {
            self.cursor = Cursor::new(&[]);
        }
        Some(result)
    }
}

// 같은 형식의 중복 필드를 거절하고 선택적인 하위 상자를 찾습니다.
pub(super) fn find(bytes: &[u8], kind: [u8; 4]) -> Result<Option<&[u8]>> {
    let mut found = None;
    for atom in Atoms::new(bytes) {
        let atom = atom?;
        if atom.kind == kind && found.replace(atom.data).is_some() {
            return Err(Error::Invalid("중복된 단일 필드입니다."));
        }
    }
    Ok(found)
}

// 필수 하위 상자가 없으면 구조 오류로 처리합니다.
pub(super) fn required(bytes: &[u8], kind: [u8; 4]) -> Result<&[u8]> {
    find(bytes, kind)?.ok_or(Error::Invalid("필수 상자가 없습니다."))
}

#[cfg(test)]
mod tests {
    use super::*;
    // 잘린 헤더와 부모 밖 길이가 반복 순회나 범위 밖 읽기를 만들지 않는지 확인합니다.
    #[test]
    fn malformed_atoms_stop() {
        for bytes in [
            &[0u8; 7][..],
            &[0, 0, 0, 4, b't', b'e', b's', b't'],
            &[0, 0, 0, 20, b't', b'e', b's', b't'],
        ] {
            let mut atoms = Atoms::new(bytes);
            assert!(atoms.next().unwrap().is_err());
            assert!(atoms.next().is_none());
        }
    }
    // 64비트 길이와 부모 끝 길이를 동일한 경계 규칙으로 읽습니다.
    #[test]
    fn extended_and_zero_sizes() {
        let bytes = [
            0, 0, 0, 1, b't', b'e', b's', b't', 0, 0, 0, 0, 0, 0, 0, 16, 0, 0, 0, 0, b'e', b'n',
            b'd', b'!',
        ];
        let atoms = Atoms::new(&bytes).collect::<Result<Vec<_>>>().unwrap();
        assert_eq!(atoms.len(), 2);
        assert!(atoms.iter().all(|atom| atom.data.is_empty()));
    }
}
