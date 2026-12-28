import { spawn } from "node:child_process";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { crc32, deflateSync } from "node:zlib";

export const repo = fileURLToPath(new URL("../../", import.meta.url));
const dotnet = process.env.EZSHOT_TEST_DOTNET ?? path.join(repo, "artifacts", "toolchain", "dotnet10", "dotnet.exe");
const dll = process.env.EZSHOT_TEST_HOST ?? path.join(repo, "src", "EzShot.DesktopHost", "bin", "Release", "net10.0-windows10.0.22621.0", "EzShot.DesktopHost.dll");

// 테스트용 RGBA PNG에서 Skia로 다시 읽을 표준 청크와 검사합을 기록합니다.
function pngChunk(type, bytes) {
  const entry = Buffer.concat([Buffer.from(type), bytes]);
  const size = Buffer.alloc(4), checksum = Buffer.alloc(4);
  size.writeUInt32BE(bytes.length);
  checksum.writeUInt32BE(crc32(entry));
  return Buffer.concat([size, entry, checksum]);
}

// 유저 파일을 열지 않고 일부 알파가 있는 단색 이미지 샘플을 만듭니다.
export function picture(width, height, color) {
  const header = Buffer.alloc(13);
  header.writeUInt32BE(width); header.writeUInt32BE(height, 4);
  header[8] = 8; header[9] = 6;
  const stride = width * 4 + 1, raw = Buffer.alloc(stride * height);
  for (let y = 0; y < height; y++) for (let x = 0; x < width; x++) raw.set(color, y * stride + 1 + x * 4);
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), pngChunk("IHDR", header),
    pngChunk("IDAT", deflateSync(raw)), pngChunk("IEND", Buffer.alloc(0))]);
}

// 지정한 Rust 호스트 또는 기존 비교 호스트를 격리 앱 폴더로 시작합니다.
export function openHost(directory, executable) {
  const args = executable ? [] : [dll];
  const child = spawn(executable ?? dotnet, [...args, "--app-dir", directory], { stdio: ["pipe", "pipe", "pipe"], windowsHide: true });
  let stderr = "";
  child.stderr.setEncoding("utf8").on("data", data => { stderr += data; });
  const pending = new Map();
  let chunks = [], received = 0, wanted = 4, response = null, id = 0;
  const exited = new Promise(resolve => child.once("exit", resolve));
  child.on("error", error => {
    for (const waiter of pending.values()) waiter.reject(error);
    pending.clear();
  });
  child.on("exit", code => {
    for (const waiter of pending.values()) waiter.reject(new Error("호스트 종료 " + code + ": " + stderr));
    pending.clear();
  });
  child.stdout.on("data", data => {
    // 큰 프레임은 필요한 길이가 모일 때만 한 번 이어 붙여 검사 도구의 복사 시간이 섞이지 않게 합니다.
    chunks.push(data); received += data.length;
    if (received < wanted) return;
    let buffer = Buffer.concat(chunks, received);
    // 아직 모자란 바이트는 다음 조각과 함께 처리하도록 남깁니다.
    const wait = length => { chunks = [buffer]; received = buffer.length; wanted = length; };
    while (true) {
      if (!response) {
        if (buffer.length < 4) return wait(4);
        const length = buffer.readInt32LE();
        if (buffer.length < length + 4) return wait(length + 4);
        response = JSON.parse(buffer.subarray(4, length + 4).toString("utf8"));
        buffer = buffer.subarray(length + 4);
      }
      const length = response.binaryLength;
      if (buffer.length < length) return wait(length);
      const binary = length ? buffer.buffer.slice(buffer.byteOffset, buffer.byteOffset + length) : undefined;
      buffer = buffer.subarray(length);
      const waiter = pending.get(response.id);
      pending.delete(response.id);
      if (response.error) waiter?.reject(new Error(response.error));
      else waiter?.resolve(binary ?? response.data);
      response = null;
    }
  });
  return {
    // 길이 접두사와 요청 식별자를 붙여 정상 이미지 명령을 시작합니다.
    call(method, args = {}) {
      const next = ++id;
      const body = Buffer.from(JSON.stringify({ id: next, method, args }));
      const length = Buffer.alloc(4);
      length.writeUInt32LE(body.length);
      return new Promise((resolve, reject) => {
        pending.set(next, { resolve, reject });
        child.stdin.write(Buffer.concat([length, body]), error => {
          if (error) { pending.delete(next); reject(error); }
        });
      });
    },
    // OEM 창이나 앱 실행 없이 표준 입력을 닫아 테스트 호스트만 종료합니다.
    async close() { child.stdin.end(); await exited; }
  };
}

