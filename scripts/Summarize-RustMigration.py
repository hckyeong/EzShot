"""명시한 이전 검증 자료를 출처·바이너리 해시와 함께 집계한다."""
import argparse
import hashlib
import json
import subprocess
from datetime import datetime, timezone
from pathlib import Path

# 파일명의 final은 과거 시험 이름이며 현재 빌드임을 뜻하지 않습니다.
EVIDENCE = (
    'package-sizes.json',
    'preview-final-managed-slim/results.json',
    'preview-final-rust-candidate/results.json',
    'image-all-managed-slim/results.json',
    'image-all-rust-candidate/results.json',
    'composition-export/benchmark.json',
    'composition-export/gif-benchmark.json',
    'mp4-output/benchmark-bounded.json',
    'rust-pixel-benchmark-final.json',
    'media-sampling-final/comparison-final.json',
    'raster-compat/cascade-all-final.json',
    'raster-compat/composition-effects-final.json',
    'audio-reference/current-compatibility.json',
    'audio-reference/pcm-pipeline-benchmark.json',
    'mp4-audio-reference/benchmark-final.json',
    'mp4-audio-reference/comparison-final.json',
    'flac-reference/benchmark-final.json',
    'mp3-reference/comparison-final.json',
    'opus-reference/independent-seek-comparison.json',
    'audio-processing-reference/stereo-benchmark.json',
    'audio-processing-reference/resampler-benchmark-after.json',
    'audio-processing-reference/composition-final.json',
    'waveform-reference/benchmark.json',
    'timeline-time-probe/summary.json',
    'runtime-boundary/verify_published.json',
)
BINARIES = ('EzShot.App.dll', 'EzShot.Core.dll', 'EzShot.Infrastructure.dll',
            'EzShot.NativeBridge.dll', 'ezshot_native.dll', 'EzShot.ImageEditing.ShareX.dll')


def sha256(path):
    """큰 파일도 일정한 메모리로 SHA-256을 계산한다."""
    digest = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            digest.update(block)
    return digest.hexdigest().upper()


def read_json(path):
    """기존 PowerShell 결과의 UTF-8 BOM을 허용해 읽는다."""
    return json.loads(path.read_text(encoding='utf-8-sig'))


def git_value(root, *args):
    """현재 작업 트리의 참고 정보를 읽고 과거 측정에 귀속하지 않는다."""
    result = subprocess.run(['git', '-C', str(root), *args], capture_output=True,
                            text=True, encoding='utf-8', errors='replace', check=False)
    return result.stdout.strip() if result.returncode == 0 else None


def package_snapshot(path):
    """현재 디스크의 용량과 주요 바이너리 해시를 새 측정으로 기록한다."""
    if not path.is_dir():
        return {'path': str(path), 'missing': True}
    files = [item for item in path.rglob('*') if item.is_file()]
    size = sum(item.stat().st_size for item in files)
    return {'path': str(path), 'bytes': size, 'mib': size / (1024 * 1024),
            'files': len(files), 'binaries': {
                name: sha256(path / name) if (path / name).is_file() else None
                for name in BINARIES},
            'sourceCorrespondence': '미검증: 디스크의 게시본이 현재 소스에서 생성됐다는 의미가 아님'}


def evidence_record(base, relative, current_hashes):
    """결과 원문과 출처를 보존하고 확인 가능한 제품 해시만 대조한다."""
    path = base / relative
    if not path.is_file():
        return {'path': relative, 'missing': True}
    data = read_json(path)
    record = {'path': relative, 'sha256': sha256(path),
              'classification': '기존 측정 자료', 'measurementCommit': None,
              'data': data, 'provenanceWarnings': []}
    execution = path.parent / 'execution.json'
    manifest = path.parent / 'product-hashes.json'
    if execution.is_file() and manifest.is_file():
        record['execution'] = read_json(execution)
        record['productManifestSha256'] = sha256(manifest)
        measured = {row['path'].replace('\\', '/'): row['sha256'].upper()
                    for row in read_json(manifest)}
        record['binaryComparison'] = {
            name: {'measured': measured.get(name), 'current': current_hashes.get(name),
                   'matches': bool(measured.get(name)) and
                              measured.get(name) == current_hashes.get(name)}
            for name in BINARIES}
    elif isinstance(data, dict) and ('NativeSha256' in data or
                                    ('library' in data and 'sha256' in data)):
        measured = str(data.get('NativeSha256', data.get('sha256'))).upper()
        record['nativeBinaryComparison'] = {
            'measured': measured, 'current': current_hashes.get('ezshot_native.dll'),
            'matches': measured == current_hashes.get('ezshot_native.dll')}
        record['provenanceWarnings'].append('네이티브 DLL 외 관리 계층·기준 도구 해시 미확인')
    else:
        record['provenanceWarnings'].append('결과에서 제품 바이너리 해시를 확인할 수 없음')
    record['provenanceWarnings'].append('측정 시점 커밋 미기록: 현재 커밋으로 대체하지 않음')
    return record


def preview_pair(records):
    """A/B 미리보기의 입력 조건을 비교하고 반복을 합산하지 않고 보존한다."""
    paths = ('preview-final-managed-slim/results.json', 'preview-final-rust-candidate/results.json')
    conditions = []
    for path in paths:
        record = next((item for item in records if item['path'] == path), {})
        rows = record.get('data', {}).get('results', [])
        condition = next((row.get('evidence') for row in rows
                          if row.get('stage') == '시작·탐색 비교 측정 조건'), None)
        conditions.append(condition)
    return {'baseline': paths[0], 'candidate': paths[1],
            'conditionsMatch': conditions[0] is not None and conditions[0] == conditions[1],
            'conditions': conditions,
            'limitation': '조건 일치는 최신 소스·실제 화면 표시·청감 동등성을 증명하지 않음'}


def main():
    """명시적 자료 목록과 현재 게시 스냅샷을 별도 필드로 저장한다."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--repo', type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument('--publish', type=Path)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    root = args.repo.resolve()
    publish = (args.publish or root / 'artifacts/publish/EzShot-win-x64-portable').resolve()
    snapshot = package_snapshot(publish)
    records = [evidence_record(root / 'artifacts/migration', path,
                               snapshot.get('binaries', {})) for path in EVIDENCE]
    report = {'schemaVersion': 1, 'generatedUtc': datetime.now(timezone.utc).isoformat(),
              'currentWorktree': {'head': git_value(root, 'rev-parse', 'HEAD'),
                                  'status': git_value(root, 'status', '--porcelain')},
              'currentDiskPackage': snapshot,
              'baselineDiskPackage': package_snapshot(root / 'artifacts/migration/baseline-20261130/portable'),
              'evidence': records, 'previewPair': preview_pair(records),
              'aggregationPolicy': '원본 수치 보존. 단계별 테스트 수·반복 횟수·성능값을 합산하지 않음.',
              'releaseReadiness': '미판정: 최종 통합 검증·설치본 및 대응 소스 검증 필요'}
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(f'집계 완료: {args.output} (기존 자료 {len(records)}개, 누락 {sum(bool(r.get("missing")) for r in records)}개)')


if __name__ == '__main__':
    main()
