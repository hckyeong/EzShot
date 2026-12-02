use crate::{
    platform::{Rect, Target, same_target},
    protocol::{Cancellation, HostResult},
};

pub struct Content {
    pub rect: Rect,
    selection: Target,
}

impl Content {
    // 단위영역 선택 경계를 그대로 사용하며 웹 접근성 속성을 시작 조건으로 요구하지 않습니다.
    pub fn resolve(target: Target, cancel: &Cancellation) -> HostResult<Self> {
        cancel.check()?;
        if !same_target(target) {
            return Err("SC-TARGET · 선택한 창의 신원 또는 경계가 변경되었습니다.".into());
        }
        let content = Self::from_selection(target)?;
        cancel.check()?;
        Ok(content)
    }

    // 클릭 위치가 포함된 선택 영역과 창 식별 정보를 함께 보존합니다.
    fn from_selection(target: Target) -> HostResult<Self> {
        let point = Rect {
            x: target.point.x,
            y: target.point.y,
            width: 1,
            height: 1,
        };
        if !target.bounds.contains(point) {
            return Err("SC-TARGET · 스크롤 입력 위치가 선택 영역에 포함되지 않습니다.".into());
        }
        Ok(Self {
            rect: target.bounds,
            selection: target,
        })
    }

    // 저장한 창·프로세스·경계·입력점과 같은 선택인지 확인합니다.
    fn matches_selection(&self, target: Target) -> bool {
        self.selection.root == target.root
            && self.selection.window == target.window
            && self.selection.process == target.process
            && self.selection.window_process == target.window_process
            && self.selection.bounds == target.bounds
            && self.selection.point.x == target.point.x
            && self.selection.point.y == target.point.y
    }

    // 매 프레임마다 취소와 실제 대상 창의 신원·경계 변경을 확인합니다.
    pub fn revalidate(&self, target: Target, cancel: &Cancellation) -> HostResult<()> {
        cancel.check()?;
        if !self.matches_selection(target) || !same_target(target) {
            return Err("SC-TARGET · 선택한 창의 신원 또는 경계가 변경되었습니다.".into());
        }
        cancel.check()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::Win32::Foundation::{HWND, POINT};

    // 화면 조회나 입력 없이 왼쪽 모니터에 놓인 단위영역 선택을 구성합니다.
    fn selection() -> Target {
        Target {
            root: HWND(1usize as *mut _),
            window: HWND(2usize as *mut _),
            process: 10,
            window_process: 11,
            bounds: Rect {
                x: -1920,
                y: -120,
                width: 1600,
                height: 1000,
            },
            point: POINT { x: -800, y: 400 },
        }
    }

    // 접근성이나 표준 스크롤바 정보 없이 선택한 물리 경계와 가장자리 클릭을 보존합니다.
    #[test]
    fn selected_bounds_are_preserved_without_document_metadata() {
        let target = selection();
        for point in [
            target.point,
            POINT { x: -1920, y: -120 },
            POINT { x: -321, y: 879 },
        ] {
            let target = Target { point, ..target };
            let content = Content::from_selection(target).unwrap();
            assert!(content.rect == target.bounds);
            assert!(content.matches_selection(target));
        }
    }

    // 오른쪽·아래쪽의 배타적 경계와 잘못된 크기는 선택 영역으로 인정하지 않습니다.
    #[test]
    fn invalid_bounds_and_outside_clicks_are_rejected() {
        let target = selection();
        for point in [
            POINT { x: -1921, y: 400 },
            POINT { x: -800, y: -121 },
            POINT { x: -320, y: 400 },
            POINT { x: -800, y: 880 },
        ] {
            assert!(Content::from_selection(Target { point, ..target }).is_err());
        }
        for (width, height) in [(0, 1000), (1600, 0), (-1, 1000), (1600, -1)] {
            let bounds = Rect {
                width,
                height,
                ..target.bounds
            };
            assert!(Content::from_selection(Target { bounds, ..target }).is_err());
        }
    }

    // 보존한 선택의 일부가 바뀌면 다음 화면을 연결하기 전에 거부합니다.
    #[test]
    fn changed_selection_is_rejected_before_window_lookup() {
        let target = selection();
        let content = Content::from_selection(target).unwrap();
        let cancel = Cancellation::new();
        for changed in [
            Target {
                root: HWND(3usize as *mut _),
                ..target
            },
            Target {
                window: HWND(4usize as *mut _),
                ..target
            },
            Target {
                process: 12,
                ..target
            },
            Target {
                window_process: 13,
                ..target
            },
            Target {
                bounds: Rect {
                    x: -1919,
                    ..target.bounds
                },
                ..target
            },
            Target {
                bounds: Rect {
                    height: 999,
                    ..target.bounds
                },
                ..target
            },
            Target {
                point: POINT { x: -801, y: 400 },
                ..target
            },
        ] {
            assert!(!content.matches_selection(changed));
            assert!(
                content
                    .revalidate(changed, &cancel)
                    .unwrap_err()
                    .starts_with("SC-TARGET")
            );
        }
    }

    // 시작과 프레임 재검증 모두 취소 시 외부 창 조회보다 먼저 중단합니다.
    #[test]
    fn cancellation_precedes_window_lookup() {
        let target = selection();
        let content = Content::from_selection(target).unwrap();
        let cancel = Cancellation::new();
        cancel.cancel();
        assert!(
            Content::resolve(target, &cancel)
                .err()
                .unwrap()
                .contains("취소")
        );
        assert!(
            content
                .revalidate(target, &cancel)
                .unwrap_err()
                .contains("취소")
        );
    }
}
