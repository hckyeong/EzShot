"""실제 데스크톱 호스트에 바이너리 영상 요청을 전달하는 무창 통합 검사입니다."""

import argparse
import json
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile


class Host:
    """호스트의 길이 프레이밍과 한 작업공간의 수명을 소유합니다."""

    # 호스트를 격리된 설정 폴더에 연결합니다.
    def __init__(self, dotnet, binary, root, rust=False):
        self.process = subprocess.Popen(
            ([str(binary)] if rust else [str(dotnet), str(binary)]) + ["--app-dir", str(root)],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
        self.request_id = 0
        self.backlog = {}

    # JSON 설명과 별개의 4바이트 길이를 먼저 씁니다.
    def send(self, method, args=None, existing=None):
        if existing is None:
            self.request_id += 1
        request_id = existing or self.request_id
        payload = json.dumps({"id": request_id, "method": method, "args": args or {}}).encode()
        self.process.stdin.write(struct.pack("<I", len(payload)) + payload)
        self.process.stdin.flush()
        return request_id

    # 헤더가 명시한 원시 바이트를 정확히 읽고 요청 식별자로 분류합니다.
    def reply(self, request_id):
        while request_id not in self.backlog:
            size = self.process.stdout.read(4)
            if len(size) != 4:
                raise RuntimeError(self.process.stderr.read().decode("utf-8", errors="replace"))
            header = json.loads(self.process.stdout.read(struct.unpack("<I", size)[0]))
            pixels = self.process.stdout.read(header["binaryLength"])
            assert len(pixels) == header["binaryLength"]
            self.backlog[header["id"]] = (header, pixels)
        return self.backlog.pop(request_id)

    # 정상 명령의 오류·자료를 검증합니다.
    def call(self, method, args=None):
        header, pixels = self.reply(self.send(method, args))
        assert not header["error"], (method, header)
        return header["data"], pixels

    # 모든 요청을 닫아 프로세스와 네이티브 사용권이 실제로 반환되는지 확인합니다.
    def close(self):
        self.process.stdin.close()
        self.process.wait(timeout=25)
        stderr = self.process.stderr.read().decode("utf-8", errors="replace")
        assert self.process.returncode == 0, stderr


# 영상 탐색 응답의 메타데이터와 원시 BGRA 길이를 검증합니다.
def pixels_at(client, seconds):
    _, pixels = client.call("video.frame", {"at": seconds})
    width, height, stride, length, pts = struct.unpack_from("<iiiiq", pixels)
    assert width > 0 and height > 0
    assert width * 4 == stride and stride * height == length == len(pixels) - 24
    assert abs(pts / 10_000_000 - seconds) < .15
    assert any(pixels[24::4])
    assert all(alpha == 255 for alpha in pixels[27::4])
    return {"width": width, "height": height, "bytes": length, "ticks": pts}


# 실제 파일을 등록하고 편집·스냅·오디오·출력·복원을 검증합니다.
def verify(client, fixture, output):
    assert client.call("host.ping")[0]["product"] == "EzShot"
    state, _ = client.call("video.open", {"paths": [str(fixture)]})
    clip = state["clips"][0]
    asset = state["assets"][0]
    assert len(state["clips"]) == 1 and asset["available"] and not asset["managed"]
    assert state["duration"] >= .5
    video = pixels_at(client, .1)
    if asset["hasAudio"]:
        assert client.call("video.prepareAudio")[0]["ready"]
        _, pcm = client.call("video.audio", {"at": .03, "frames": 2400})
        rate, channels, frames, _, start = struct.unpack_from("<iiiiq", pcm)
        assert (rate, channels, frames, start) == (48000, 2, 2400, 1440)
        assert len(pcm) == 24 + frames * channels * 4
        assert any(pcm[24:])
    client.call("video.command", {"operation": "trim", "id": clip["id"], "start": 0, "end": .5})
    state, _ = client.call("video.command", {"operation": "split", "id": clip["id"], "at": .25})
    assert len(state["clips"]) == 2
    selected, _ = client.call("video.command", {"operation": "selectAll"})
    assert len(selected["selection"]["clipIds"]) == 2
    faster, _ = client.call("video.command", {"operation": "speed", "value": 2})
    assert all(item["playbackSpeed"] == 2 for item in faster["clips"])
    restored, _ = client.call("video.command", {"operation": "undo"})
    assert all(item["playbackSpeed"] == 1 for item in restored["clips"])
    assert len(restored["selection"]["clipIds"]) == 2
    client.call("video.interaction", {"active": True})
    placements, _ = client.call("video.placeDraft", {"dx": 17, "dy": 9, "handle": -1, "snap": False})
    assert placements["placements"]
    _, changed_tiles = client.call("video.draftTiles", {"kind": "place", "dx": 17, "dy": 9, "handle": -1, "snap": False})
    prefix = struct.unpack_from("<I", changed_tiles)[0]
    header = json.loads(changed_tiles[4:4+prefix])
    assert header["draft"]["placements"] and header["tiles"]
    assert len(changed_tiles) == 4 + prefix + sum(tile["width"]*tile["height"]*4 for tile in header["tiles"])
    _, second_tiles = client.call("video.draftTiles", {"kind": "place", "dx": 18, "dy": 9, "handle": -1, "snap": False})
    prefix = struct.unpack_from("<I", second_tiles)[0]
    assert json.loads(second_tiles[4:4+prefix])["draft"]["placements"]
    _, trim = client.call("video.trimFrame", {"id": restored["clips"][0]["id"], "sourceTime": .25, "end": True})
    *_, trim_ticks = struct.unpack_from("<iiiiq", trim)
    assert 0 <= trim_ticks < 2_500_000
    client.call("video.interaction", {"active": False})
    text, _ = client.call("video.command", {"operation": "addEffect", "kind": "Text", "x": 2, "y": 3, "width": 4, "height": 4,
        "start": 0, "end": .45, "style": {"text": "영상 확인", "fontSize": 20}})
    effect = text["effects"][0]
    assert effect["style"]["text"] == "영상 확인" and effect["width"] > 4 and effect["height"] > 4
    updated, _ = client.call("video.command", {"operation": "effectStyle", "id": effect["id"], "style": {"text": "바뀐 영상", "opacity": .73}})
    assert updated["effects"][0]["style"]["text"] == "바뀐 영상" and updated["effects"][0]["style"]["opacity"] == .73
    client.call("video.command", {"operation": "seek", "at": .15})
    pixels_at(client, .15)
    exported, _ = client.call("video.export", {"path": str(output), "scale": .5, "bitrate": 700_000})
    assert Path(exported["path"]) == output and output.stat().st_size > 1000
    with output.open("rb") as stream:
        assert stream.read(8)[4:] == b"ftyp"
    gif = output.with_suffix(".gif")
    client.call("video.export", {"path": str(gif), "scale": .25, "fps": 8})
    assert gif.read_bytes()[:6] in (b"GIF89a", b"GIF87a")
    proxy = output.with_name("프록시.mp4")
    client.call("video.export", {"path": str(proxy), "proxy": True, "bitrate": 700_000})
    assert proxy.read_bytes()[4:8] == b"ftyp"
    _, thumbnail = client.call("video.thumbnail", {"assetId": asset["id"]})
    assert len(thumbnail) > 128
    if asset["hasAudio"]:
        wave, _ = client.call("video.waveform", {"assetId": asset["id"], "start": 0, "end": .25, "columns": 48, "detailed": False})
        assert not wave["failed"] and any(item["rms"] for item in wave["bins"])
    request = client.send("video.frame", {"at": .3})
    client.send("__cancel", existing=request)
    canceled, late = client.reply(request)
    assert not late or not canceled["error"]
    if canceled["error"]:
        assert "취소" in canceled["error"]
    client.call("video.close")
    opened, _ = client.call("video.open")
    assert opened["projectId"] == state["projectId"] and len(opened["clips"]) == 2
    client.call("video.close")
    return {"preview": video, "assets": len(opened["assets"]), "clips": len(opened["clips"]),
            "outputBytes": output.stat().st_size, "gifBytes": gif.stat().st_size, "proxyBytes": proxy.stat().st_size, "audio": asset["hasAudio"], "requestCanceled": bool(canceled["error"])}


# 검사 폴더 안에서만 호스트를 실행하고 결과 요약을 남깁니다.
def main():
    parser = argparse.ArgumentParser()
    for name in ("dotnet", "host", "fixture", "scratch"):
        parser.add_argument(name, type=lambda path: Path(path).resolve())
    parser.add_argument("--rust", action="store_true")
    parser.add_argument("--renderer-dir", type=lambda path: Path(path).resolve())
    config = parser.parse_args()
    if config.rust and config.renderer_dir is None:
        parser.error("Rust 호스트 검사에 네이티브 렌더러 폴더가 필요합니다.")
    config.scratch.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="ezshot-desktop-video-", dir=config.scratch) as directory:
        root = Path(directory)
        if config.rust:
            for name in ("libSkiaSharp.dll", "libHarfBuzzSharp.dll"):
                shutil.copy2(config.renderer_dir / name, root / name)
        client = Host(config.dotnet, config.host, root, config.rust)
        try:
            print(json.dumps(verify(client, config.fixture, root / "결과.mp4"), ensure_ascii=False))
        finally:
            client.close()


if __name__ == "__main__":
    main()
