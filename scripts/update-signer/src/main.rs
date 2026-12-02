use minisign::{KeyPair, PublicKey, SecretKey};
use std::{env, fs, io::Cursor, path::Path};

// 빌드 전용 서명 도구는 키 내용을 출력하지 않고 생성 또는 서명·검증만 수행합니다.
fn main() {
    if let Err(error) = run() {
        eprintln!("업데이트 서명 작업 실패: {error}");
        std::process::exit(1);
    }
}

// 기존 키를 덮어쓰지 않으며 게시할 파일의 서명은 지정한 공개키로 다시 검증합니다.
fn run() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<String> = env::args().skip(1).collect();
    match args.first().map(String::as_str) {
        Some("init") if args.len() == 3 => {
            if Path::new(&args[1]).exists() || Path::new(&args[2]).exists() {
                return Err("기존 서명 키를 덮어쓸 수 없습니다.".into());
            }
            let pair = KeyPair::generate_unencrypted_keypair()?;
            fs::write(&args[1], pair.sk.to_box(None)?.to_string())?;
            fs::write(&args[2], pair.pk.to_box()?.to_string())?;
        }
        Some("sign") if args.len() == 5 => {
            let secret = SecretKey::from_unencrypted_box(fs::read_to_string(&args[1])?.into())?;
            let public = PublicKey::from_file(&args[2])?;
            let bytes = fs::read(&args[3])?;
            let signature =
                minisign::sign(Some(&public), &secret, Cursor::new(&bytes), None, None)?;
            minisign::verify(&public, &signature, Cursor::new(&bytes), true, false, false)?;
            fs::write(&args[4], signature.to_string())?;
        }
        _ => return Err("사용법: init 비밀키 공개키 | sign 비밀키 공개키 입력 서명".into()),
    }
    Ok(())
}
