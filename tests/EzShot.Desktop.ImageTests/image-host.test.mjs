import assert from "node:assert/strict";
import fs from "node:fs/promises";
import path from "node:path";
import { test } from "node:test";
import { parseImageFrame } from "../../src/EzShot.Desktop/src/image-editor-frame.ts";
import { openHost, picture, repo } from "./image-test-host.mjs";

// 펜·텍스트·선택의 실제 입력 순서를 작은 메타데이터로 보냅니다.
function at(kind, x, y) { return { kind, x, y, shift: false, alt: false }; }

test("ShareX 편집, 타일 프레임, 이력, 픽셀 변형, 저장과 설정의 실제 호스트 경계", { timeout: 45_000 }, async () => {
  const artifacts = await fs.realpath(path.join(repo, "artifacts"));
  const scratch = await fs.mkdtemp(path.join(artifacts, "I-"));
  const directory = path.join(scratch, "A".repeat(Math.max(1, 63 - scratch.length - 1)));
  await fs.mkdir(directory);
  let host = openHost(directory);
  try {
    const catalog = await host.call("image.catalog");
    assert.deepEqual(catalog.groups.map(group => group.title), ["영역 선택", "그리기", "주석·삽입", "강조·가리기", "변형", "배경·효과"]);
    assert.ok(catalog.effects.length > 20);
    let state = await host.call("image.open", { blank: true });
    const generation = state.generation;
    const call = (method, args = {}) => host.call(method, { generation, ...args });
    const frame = async () => parseImageFrame(await call("image.frame"));
    assert.deepEqual([state.width, state.height, state.isAwaitingFirstImage], [2000, 1500, true]);

    const input = path.join(directory, "원본.png");
    const output = path.join(directory, "편집.png");
    await fs.writeFile(input, picture(600, 32, [28, 70, 200, 128]));
    state = await call("image.insert", { paths: [input] });
    assert.deepEqual([state.width, state.height, state.isAwaitingFirstImage], [600, 32, false]);
    const base = await frame();
    const first = base.parts[0].pixels;
    assert.equal(first[3], 128);
    assert.ok(Math.abs(first[0] - 28) <= 1 && Math.abs(first[2] - 200) <= 1);

    await call("image.tool", { tool: "Pen" });
    await call("image.pointer", { events: [at("down", 8, 10), at("move", 18, 10), at("move", 28, 10), at("move", 245, 10)] });
    const pending = await frame();
    assert.equal(pending.mode, 2);
    assert.ok(pending.parts.some(part => part.layer === 2));
    const receivedTiles = new Map();
    // 브라우저의 레이어와 타일 갱신 규칙을 같은 위치의 픽셀 교체로 비교합니다.
    const applyTiles = packet => {
      for (const part of packet.parts) receivedTiles.set([part.layer, part.x, part.y].join(":"), Buffer.from(part.pixels));
    };
    applyTiles(pending);
    await call("image.pointer", { events: [at("move", 270, 10), at("move", 300, 10)] });
    applyTiles(await frame());
    await call("image.pointer", { events: [at("move", 310, 10), at("move", 325, 10)] });
    const nearby = await frame();
    assert.equal(nearby.mode, 3);
    assert.deepEqual(nearby.parts.map(part => [part.layer, part.x]), [[2, 256]]);
    applyTiles(nearby);
    const rebuilt = parseImageFrame(await call("image.frame", { force: true }));
    assert.equal(rebuilt.mode, 2);
    assert.equal(rebuilt.parts.length, receivedTiles.size);
    for (const part of rebuilt.parts)
      assert.deepEqual(Buffer.from(part.pixels), receivedTiles.get([part.layer, part.x, part.y].join(":")));

    state = await call("image.pointer", { events: [at("up", 330, 10)] });
    assert.equal(state.canUndo, true);
    const painted = await call("image.sample", { x: 20, y: 10 });
    // 이미지 샘플은 기존 ShareX Render에서 직접 읽으며 같은 픽셀의 프레임 RGBA와 비교합니다.
    assert.match(painted, /^#[0-9A-F]{8}$/);
    assert.ok(parseInt(painted.slice(1, 3), 16) > 128 && parseInt(painted.slice(3, 5), 16) > 28);
    const committed = (await frame()).parts[0].pixels;
    const rgba = [3, 5, 7, 1].map(index => parseInt(painted.slice(index, index + 2), 16));
    const pixel = (10 * 600 + 20) * 4;
    assert.deepEqual([...committed.slice(pixel, pixel + 4)], rgba);

    state = await call("image.command", { action: "undo" });
    assert.equal(state.canRedo, true);
    assert.deepEqual((await frame()).parts[0].pixels, first);
    await call("image.command", { action: "redo" });
    assert.deepEqual((await frame()).parts[0].pixels, committed);

    await call("image.tool", { tool: "Text" });
    state = await call("image.pointer", { events: [at("down", 2, 14), at("up", 2, 14)] });
    assert.equal(state.inline.content, "");
    state = await call("image.text", { version: state.inline.version, text: "가", width: 12, height: 16 });
    assert.equal(state.inline, null);
    assert.equal(state.selection, false);

    await call("image.tool", { tool: "MarqueeSelection" });
    state = await call("image.pointer", { events: [at("down", 3, 3), at("move", 10, 17), at("up", 10, 17)] });
    assert.equal(state.pixelSelection.length, 4);
    state = await call("image.command", { action: "pixelTransform" });
    assert.equal(state.pixelTransform, true);
    assert.equal((await frame()).mode, 4);
    await call("image.command", { action: "pixelCancel" });
    await call("image.save", { path: output });
    const bytes = await fs.readFile(output);
    assert.deepEqual([...bytes.subarray(0, 8)], [137, 80, 78, 71, 13, 10, 26, 10]);
    const transfer = await host.call("image.history.transfer", { ids: [state.id] });
    assert.equal(transfer.length, 1);
    assert.ok(transfer[0].length < 260 && transfer[0].length + 18 >= 260, "기존 중첩 경로만 Windows 길이 한도를 넘는 입력입니다.");
    assert.deepEqual(await fs.readFile(transfer[0]), bytes);
    state = await host.call("image.open", { path: output });
    assert.notEqual(state.generation, generation);
    assert.deepEqual([state.width, state.height], [600, 32]);
    await assert.rejects(call("image.command", { action: "undo" }), /취소/);

    await host.call("image.preferences.save", { values: { thickness: 11, "Background.color": "#80AB1234", injected: 12 } });
    const preferences = await host.call("image.preferences.get");
    assert.equal(preferences.thickness, 11);
    assert.equal(preferences["Background.color"], "#80AB1234");
    assert.equal("injected" in preferences, false);
    await host.call("image.close");
    await host.close();
    host = openHost(directory);
    const restored = await host.call("image.preferences.get");
    assert.equal(restored.thickness, 11);
    assert.equal(restored["Background.color"], "#80AB1234");
    assert.equal("injected" in restored, false);
  } finally {
    await host.close();
    if (path.dirname(scratch) === artifacts && path.basename(scratch).startsWith("I-"))
      await fs.rm(scratch, { recursive: true, force: true });
  }
});
