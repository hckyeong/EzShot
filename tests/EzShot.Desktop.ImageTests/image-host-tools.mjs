import assert from "node:assert/strict";
import { at, check, compare, openLab, painted, pattern } from "./image-lab.mjs";

// 초기화·전체 선택·반복 이동·복제 이동과 최근 캡처 시각을 격리 호스트에서 확인합니다.
const lab = await openLab(process.argv[2] ?? "artifacts/dev/EzShot-tauri-rust-preview");
const white = () => [255, 255, 255, 255];
const corners = polygon => polygon.map(point => point.x + "," + point.y);

try {
  await check("초기화는 실행 취소 한 번으로 모두 되돌아온다", async () => {
    await lab.open(painted(64, 48, pattern));
    const original = await lab.pixels();
    await lab.draw("Rectangle", [10, 10], [40, 30]);
    await lab.call("image.expand", { left: 10, top: 0, right: 0, bottom: 6 });
    await lab.draw("Ellipse", [20, 10], [50, 40]);
    const edited = await lab.pixels();
    let state = await lab.command("reset");
    assert.deepEqual([state.width, state.height, state.hasChanges, state.canUndo], [64, 48, false, true]);
    assert.equal(compare(await lab.pixels(), original).count, 0);
    state = await lab.command("undo");
    assert.deepEqual([state.width, state.height, state.hasChanges], [74, 54, true]);
    assert.equal(compare(await lab.pixels(), edited).count, 0);
    state = await lab.command("redo");
    assert.equal(compare(await lab.pixels(), original).count, 0);
    assert.equal(state.canRedo, false);
  });
  await check("바뀐 것이 없으면 초기화 이력을 만들지 않는다", async () => {
    await lab.open(painted(64, 48, white));
    assert.equal((await lab.command("reset")).canUndo, false);
  });
  await check("초기화를 되돌리면 단계 번호도 이어진다", async () => {
    await lab.open(painted(200, 100, white));
    for (const x of [10, 60]) await lab.draw("Step", [x, 10], [x + 30, 40]);
    await lab.command("reset"); await lab.command("undo");
    await lab.draw("Step", [110, 10], [140, 40]);
    const three = await lab.pixels();
    await lab.open(painted(200, 100, white));
    for (const x of [10, 60, 110]) await lab.draw("Step", [x, 10], [x + 30, 40]);
    assert.equal(compare(await lab.pixels(), three).count, 0);
  });
  await check("빈 캔버스를 초기화한 뒤 첫 사진은 다시 캔버스 크기를 맞춘다", async () => {
    const photo = await lab.open(painted(90, 70, pattern));
    let state = await lab.blank();
    assert.equal(state.isAwaitingFirstImage, true);
    await lab.draw("Rectangle", [100, 100], [300, 300]);
    state = await lab.command("reset");
    assert.equal(state.isAwaitingFirstImage, true);
    state = await lab.call("image.insert", { ids: [photo.id] });
    assert.deepEqual([state.width, state.height], [90, 70]);
    await lab.command("undo"); state = await lab.command("undo");
    assert.deepEqual([state.width, state.isAwaitingFirstImage], [2000, false]);
    state = await lab.command("undo");
    assert.deepEqual([state.isAwaitingFirstImage, state.canUndo], [true, false]);
  });
  await check("전체 선택은 이력 없이 캔버스를 고르고 선택 해제는 영역까지 푼다", async () => {
    await lab.open(painted(64, 48, pattern));
    await lab.tool("Rectangle");
    let state = await lab.command("selectAll");
    assert.deepEqual(corners(state.pixelSelection), ["0,0", "64,0", "64,48", "0,48"]);
    assert.deepEqual([state.toolId, state.canUndo, state.selection], ["Select", false, false]);
    state = await lab.command("deselect");
    assert.deepEqual([state.pixelSelection.length, state.canUndo], [0, false]);
    await lab.command("selectAll");
    state = await lab.command("delete");
    assert.equal(state.canUndo, true);
    assert.equal((await lab.pixels()).pixels.some(value => value), false);
    await lab.command("undo");
    assert.deepEqual(at(await lab.pixels(), 5, 5), pattern(5, 5));
  });
  await check("변형 중 선택 해제는 옮기던 픽셀을 되돌린다", async () => {
    await lab.open(painted(64, 48, pattern));
    const before = await lab.pixels();
    await lab.command("selectAll");
    await lab.tool("Select"); await lab.command("selectAll");
    await lab.drag([[20, 20], [30, 25]]);
    const state = await lab.command("deselect");
    assert.deepEqual([state.pixelTransform, state.canUndo], [false, false]);
    assert.equal(compare(await lab.pixels(), before).count, 0);
  });
  await check("누르고 있는 이동은 실행 취소 한 번, 다시 누르면 새 단계다", async () => {
    await lab.open(painted(64, 48, white));
    await lab.draw("Rectangle", [10, 10], [30, 30]);
    await lab.tool("Select"); await lab.drag([[10, 20]]);
    const start = await lab.pixels();
    await lab.call("image.nudge", { x: 1, y: 0 });
    for (let count = 0; count < 9; count++) await lab.call("image.nudge", { x: 1, y: 0, repeat: true });
    const first = await lab.pixels();
    assert.deepEqual(at(first, 20, 20), at(start, 10, 20));
    await lab.call("image.nudge", { x: 0, y: 1 });
    await lab.call("image.nudge", { x: 0, y: 1, repeat: true });
    await lab.command("undo");
    assert.equal(compare(await lab.pixels(), first).count, 0, "두 번째 누름만 되돌아가야 함");
    await lab.command("undo");
    assert.equal(compare(await lab.pixels(), start).count, 0, "처음 위치로 한 번에 돌아가야 함");
    await lab.command("redo");
    assert.equal(compare(await lab.pixels(), first).count, 0);
    await lab.call("image.nudge", { x: 1, y: 0 });
    await lab.option("thickness", 9);
    await lab.call("image.nudge", { x: 1, y: 0, repeat: true });
    let state = await lab.command("undo");
    assert.equal(state.options.thickness, 9, "사이에 다른 변경이 있으면 합치지 않아야 함");
    await lab.call("image.nudge", { x: 1, y: 0 });
    const kept = await lab.pixels();
    await lab.command("deselect");
    state = await lab.drag([[22, 12]]);
    assert.equal(state.state.selection, true, "도형을 다시 선택해야 함");
    await lab.call("image.nudge", { x: 1, y: 0, repeat: true });
    await lab.command("undo");
    assert.equal(compare(await lab.pixels(), kept).count, 0, "다시 선택하면 앞선 이동과 합치지 않아야 함");
  });
  await check("Alt로 끌면 원래 도형을 두고 복제본이 옮겨진다", async () => {
    await lab.open(painted(120, 80, white));
    await lab.tool("Rectangle"); await lab.option("Rectangle.fill", "단색"); await lab.option("color", "#FF0000FF");
    await lab.drag([[10, 10], [30, 30]]);
    const start = await lab.pixels();
    await lab.tool("Select");
    const held = await lab.drag([[20, 20], [22, 21]], { alt: true });
    assert.equal(compare(await lab.pixels(), start).count, 0, "제자리에서 누르기만 하면 복제하지 않아야 함");
    assert.equal(held.state.selection, true);
    const moved = await lab.drag([[20, 20], [50, 30], [80, 50]], { alt: true });
    const copied = await lab.pixels();
    assert.equal(compare(moved.dragged, copied, 1.01).count, 0);
    assert.deepEqual([at(copied, 20, 20), at(copied, 80, 50)], [[0, 0, 255, 255], [0, 0, 255, 255]]);
    assert.equal(moved.state.selection, true);
    await lab.call("image.nudge", { x: 5, y: 0 });
    const nudged = await lab.pixels();
    assert.deepEqual(at(nudged, 20, 20), [0, 0, 255, 255], "선택은 복제본이어야 함");
    await lab.command("undo"); await lab.command("undo");
    assert.equal(compare(await lab.pixels(), start).count, 0);
    await lab.command("redo");
    assert.equal(compare(await lab.pixels(), copied).count, 0);
  });
  await check("복제 도중 취소하면 흔적이 남지 않는다", async () => {
    await lab.open(painted(120, 80, white));
    await lab.draw("Rectangle", [10, 10], [30, 30]);
    const start = await lab.pixels();
    await lab.tool("Select");
    await lab.drag([[10, 20], [50, 30], [80, 50]], { alt: true, release: false });
    const state = await lab.call("image.pointer", { events: [{ kind: "cancel" }] });
    assert.equal(compare(await lab.pixels(), start).count, 0);
    assert.equal(state.canRedo, false);
    await lab.command("undo");
    assert.equal((await lab.command("undo")).canUndo, false);
  });
  await check("사진도 Alt로 복제하며 캔버스가 함께 넓어진다", async () => {
    const photo = await lab.open(painted(40, 40, pattern));
    await lab.open(painted(100, 80, white));
    await lab.call("image.insert", { ids: [photo.id], x: 10, y: 10 });
    const before = await lab.pixels();
    const moved = await lab.drag([[30, 30], [60, 40], [110, 60]], { alt: true });
    const after = await lab.pixels();
    assert.deepEqual([after.width, after.height], [130, 80]);
    assert.deepEqual([at(after, 15, 15), at(after, 95, 45)], [at(before, 15, 15), at(before, 15, 15)]);
    assert.equal(moved.state.selection, true);
    await lab.command("undo");
    assert.equal(compare(await lab.pixels(), before).count, 0);
  });
  await check("스포트라이트를 끄는 동안에도 확정될 순서로 보인다", async () => {
    await lab.open(painted(100, 80, white));
    await lab.tool("Rectangle"); await lab.option("Rectangle.fill", "단색"); await lab.option("color", "#FF0000FF");
    await lab.drag([[60, 10], [90, 30]]);
    const drawn = await lab.draw("Spotlight", [10, 10], [50, 60]);
    const result = compare(drawn.dragged, await lab.pixels(), 1.01);
    assert.equal(result.count, 0, JSON.stringify(result));
  });
  await check("화살표는 촉 끝이 가장 바깥이고 반투명해도 고르게 칠해진다", async () => {
    for (const [head, to, left, inside] of [
      ["끝에 표시", 150, 20, [30, 60, 80, 120]], ["양쪽에 표시", 150, 30, [50, 80, 100, 130]],
      ["끝에 표시", 50, 26, [32, 40]], ["양쪽에 표시", 50, 30, [36, 40]]
    ]) {
      await lab.open(painted(200, 100, white));
      const blank = await lab.pixels(), name = head + " " + (to - 30) + "px";
      await lab.tool("Arrow");
      for (const [key, value] of [["thickness", 20], ["color", "#800000FF"], ["Arrow.arrowhead", head]]) await lab.option(key, value);
      await lab.draw("Arrow", [30, 50], [to, 50]);
      const image = await lab.pixels(), drawn = compare(image, blank);
      assert.deepEqual([drawn.left, drawn.right], [left, to], name + "의 양 끝 위치");
      assert.deepEqual(at(image, to - 10, 43), white(), name + "의 촉 끝은 몸통보다 좁아야 함");
      const colors = new Set(inside.map(x => String(at(image, x, 50))));
      assert.deepEqual([colors.size, colors.has(String(white()))], [1, false], name + "의 색: " + [...colors].join(" / "));
    }
  });
  await check("최근 캡처의 시각은 이 PC의 지역 시각이다", async () => {
    await lab.open(painted(20, 20, white));
    const [{ date }] = await lab.call("image.history");
    assert.match(date, /^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}$/);
    const gap = Math.abs(new Date(date.replace(" ", "T")) - new Date());
    assert.ok(gap < 60_000, date + "는 지금과 " + Math.round(gap / 60_000) + "분 차이");
  });
} finally { await lab.close(); }
