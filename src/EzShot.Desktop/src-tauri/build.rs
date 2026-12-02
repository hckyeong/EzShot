// 배포 버전 변경을 추적하고 Tauri 설정과 보안 권한을 빌드에 등록합니다.
fn main() {
    println!("cargo:rerun-if-env-changed=EZSHOT_BUILD_VERSION");
    tauri_build::build();
}
