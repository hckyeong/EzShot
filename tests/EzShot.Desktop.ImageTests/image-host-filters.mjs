import assert from "node:assert/strict";
import { join } from "node:path";
import { at, check, compare, openLab, painted, pattern } from "./image-lab.mjs";

// 모자이크·흐림·스마트 지우개·돋보기·그림자가 실제 픽셀을 바꾸는지 격리 호스트에서 확인합니다.
const lab = await openLab(process.argv[2] ?? "artifacts/dev/EzShot-tauri-rust-preview");
const solid = (...color) => () => color;
const inside = (x, y) => x >= 20 && x < 60 && y >= 20 && y < 60;

// 영역 밖이 그대로인지와 영역 안의 알파·색 변화를 함께 확인합니다.
function covered(before, after) {
  assert.equal(after.width, before.width); assert.equal(after.height, before.height);
  let changed = 0;
  for (let y = 0; y < before.height; y++) for (let x = 0; x < before.width; x++) {
    const a = at(before, x, y), b = at(after, x, y);
    assert.equal(b[3], a[3], `(${x},${y})의 투명도가 바뀜`);
    if (!inside(x, y)) assert.deepEqual(b, a, `영역 밖 (${x},${y})이 바뀜`);
    else if (a[3] && a.some((value, index) => Math.abs(value - b[index]) > 3)) changed++;
  }
  assert.ok(changed > 1200, `가려진 픽셀이 ${changed}개뿐임`);
}

try {
  for (const tool of ["Pixelate", "Blur"]) {
    await check(tool + ": 불투명 그림에서 영역 안만 바뀐다", async () => {
      await lab.open(painted(80, 80, pattern));
      const before = await lab.pixels();
      await lab.draw(tool, [20, 20], [60, 60]);
      covered(before, await lab.pixels());
    });
    await check(tool + ": 반투명 그림의 투명도를 지키고 원래 무늬가 비치지 않는다", async () => {
      await lab.open(painted(80, 80, (x, y) => [...pattern(x, y).slice(0, 3), 128]));
      const before = await lab.pixels();
      await lab.draw(tool, [20, 20], [60, 60]);
      const after = await lab.pixels();
      covered(before, after);
      let rough = 0;
      for (let y = 25; y < 55; y++) for (let x = 25; x < 54; x++) {
        const gap = Math.abs(at(after, x, y)[0] - at(after, x + 1, y)[0]);
        if (gap > 40) rough++;
      }
      assert.ok(rough < 30, `가린 뒤에도 이웃 픽셀이 ${rough}곳에서 크게 다름`);
    });
    await check(tool + ": 투명한 픽셀의 빈 색이 번져 어두워지지 않는다", async () => {
      await lab.open(painted(80, 80, (x, y) => x < 40 ? [0, 0, 0, 0] : [200, 120, 60, 255]));
      await lab.draw(tool, [20, 20], [60, 60]);
      const after = await lab.pixels();
      for (const x of [40, 41, 45, 58]) for (const [index, value] of [200, 120, 60].entries()) assert.ok(Math.abs(at(after, x, 40)[index] - value) <= 3, `(${x},40) 색 ${at(after, x, 40)}`);
      assert.equal(at(after, 39, 40)[3], 0);
    });
    await check(tool + ": 빈 캔버스에 붙여 넣은 사진도 가린다", async () => {
      const photo = await lab.open(painted(80, 80, pattern));
      await lab.blank();
      await lab.call("image.insert", { ids: [photo.id], x: 0, y: 0 });
      const before = await lab.pixels();
      await lab.draw(tool, [20, 20], [60, 60]);
      covered(before, await lab.pixels());
    });
    await check(tool + ": 먼저 그린 글자·도형도 함께 가린다", async () => {
      await lab.open(painted(80, 80, solid(255, 255, 255, 255)));
      await lab.option("color", "#FF0000FF").catch(() => {});
      await lab.tool("Rectangle"); await lab.option("Rectangle.fill", "단색"); await lab.option("color", "#FF0000FF");
      await lab.drag([[30, 30], [35, 50]]);
      const before = await lab.pixels();
      assert.deepEqual(at(before, 32, 40), [0, 0, 255, 255]);
      await lab.draw(tool, [20, 20], [60, 60]);
      const after = await lab.pixels(), value = at(after, 32, 40);
      assert.ok(value[2] === 255 && value[0] > 5 && value[0] < 250, "도형과 바탕이 섞인 색이어야 함: " + value);
      for (const [x, y] of [[19, 40], [60, 40], [40, 19], [40, 60]]) assert.deepEqual(at(after, x, y), at(before, x, y));
    });
    await check(tool + ": 끄는 동안과 놓은 뒤, 다시 고칠 때의 그림이 같다", async () => {
      const photo = await lab.open(painted(80, 80, pattern));
      await lab.blank();
      await lab.call("image.insert", { ids: [photo.id], x: 0, y: 0 });
      const drawn = await lab.draw(tool, [20, 20], [60, 60]);
      const first = compare(drawn.dragged, await lab.pixels(), 1.01);
      assert.equal(first.count, 0, "그리는 중 " + JSON.stringify(first));
      await lab.tool("Select");
      const moved = await lab.drag([[40, 40], [42, 44], [50, 46]]);
      const second = compare(moved.dragged, await lab.pixels(), 1.01);
      assert.equal(second.count, 0, "옮기는 중 " + JSON.stringify(second));
    });
  }
  await check("모자이크 칸은 한 칸 안에서 한 가지 색이다", async () => {
    await lab.open(painted(80, 80, pattern));
    await lab.tool("Pixelate"); await lab.option("Pixelate.blockSize", 10);
    await lab.drag([[20, 20], [40, 40], [60, 60]]);
    const after = await lab.pixels();
    for (let y = 20; y < 60; y++) for (let x = 20; x < 60; x++) assert.deepEqual(at(after, x, y), at(after, x - x % 10, y - y % 10));
  });
  await check("가린 영역 아래에서 사진을 옮기면 끄는 동안에도 계속 가려진다", async () => {
    const photo = await lab.open(painted(40, 40, pattern));
    await lab.open(painted(100, 100, solid(240, 240, 240, 255)));
    await lab.call("image.insert", { ids: [photo.id], x: 5, y: 5 });
    await lab.tool("Pixelate"); await lab.option("Pixelate.blockSize", 20);
    await lab.drag([[40, 40], [60, 60], [90, 90]]);
    await lab.tool("Select");
    const moved = await lab.drag([[15, 15], [30, 30], [55, 52]], { alt: false });
    assert.equal(moved.state.canUndo, true);
    const result = compare(moved.dragged, await lab.pixels(), 1.6);
    assert.equal(result.count, 0, JSON.stringify(result));
  });
  await check("반투명한 그림과 사진을 옮길 때도 끄는 동안과 놓은 뒤가 같다", async () => {
    const photo = await lab.open(painted(40, 40, (x, y) => [...pattern(x, y).slice(0, 3), 128]));
    await lab.open(painted(120, 120, solid(100, 100, 100, 128)));
    await lab.call("image.insert", { ids: [photo.id], x: 5, y: 5 });
    await lab.draw("Blur", [40, 40], [100, 100]);
    await lab.tool("Select");
    const moved = await lab.drag([[20, 20], [55, 55]]);
    const result = compare(moved.dragged, await lab.pixels(), 2.1);
    assert.equal(result.count, 0, JSON.stringify(result));
  });
  await check("가려진 그림은 PNG로 저장해도 같다", async () => {
    await lab.open(painted(80, 80, (x, y) => [...pattern(x, y).slice(0, 3), x < 50 ? 255 : 140]));
    await lab.draw("Pixelate", [20, 20], [60, 60]);
    const shown = await lab.pixels(), path = join(lab.root, "saved.png");
    await lab.call("image.save", { path });
    lab.adopt(await lab.call("image.open", { path }));
    const result = compare(shown, await lab.pixels(), 1.01);
    assert.equal(result.count, 0, JSON.stringify(result));
  });
  await check("지우개로 일부를 지우면 그 자리만 원래 그림이 보인다", async () => {
    await lab.open(painted(80, 80, pattern));
    const before = await lab.pixels();
    await lab.draw("Pixelate", [20, 20], [60, 60]);
    const hidden = await lab.pixels();
    await lab.tool("Eraser"); await lab.option("Eraser.mode", "픽셀 지우기"); await lab.option("Eraser.size", 10);
    const erased = await lab.drag([[30, 40], [31, 40]]);
    const after = await lab.pixels();
    assert.deepEqual(at(after, 30, 40), at(before, 30, 40));
    assert.deepEqual(at(after, 50, 40), at(hidden, 50, 40));
    assert.equal(compare(erased.dragged, after, 1.01).count, 0);
  });
  await check("돋보기와 스마트 지우개도 붙여 넣은 사진을 읽는다", async () => {
    const photo = await lab.open(painted(80, 80, (x, y) => x < 40 ? [250, 10, 10, 255] : [10, 10, 250, 255]));
    await lab.blank();
    await lab.call("image.insert", { ids: [photo.id], x: 0, y: 0 });
    await lab.tool("Magnify"); await lab.option("Magnify.scale", 4);
    await lab.drag([[24, 20], [40, 30], [64, 40]]);
    let after = await lab.pixels();
    assert.deepEqual(at(after, 25, 30), [250, 10, 10, 255], "돋보기 왼쪽 " + at(after, 25, 30));
    assert.deepEqual(at(after, 60, 30), [10, 10, 250, 255]);
    await lab.command("undo");
    await lab.tool("Rectangle"); await lab.option("Rectangle.fill", "단색"); await lab.option("color", "#FF00FF00");
    await lab.drag([[10, 50], [20, 60]]);
    await lab.draw("SmartEraser", [2, 44], [30, 70]);
    after = await lab.pixels();
    assert.deepEqual(at(after, 15, 55), [250, 10, 10, 255], "지운 자리 " + at(after, 15, 55));
  });
  await check("그림자는 바깥 여백에 실제로 보이고 원본 픽셀은 그대로다", async () => {
    await lab.open(painted(60, 40, pattern));
    const before = await lab.pixels();
    await lab.tool("Shadow"); await lab.option("Shadow.blur", 12); await lab.option("Shadow.opacity", 50);
    await lab.call("image.effect.apply", { id: "", values: {} });
    const after = await lab.pixels();
    assert.equal(after.width, 60 + 48 + 5); assert.equal(after.height, 40 + 48 + 5);
    for (let y = 0; y < 40; y++) for (let x = 0; x < 60; x++) assert.deepEqual(at(after, x + 24, y + 24), at(before, x, y));
    const [near, middle, far] = [24 + 60 + 2, 24 + 60 + 10, after.width - 1].map(x => at(after, x, 24 + 22));
    assert.ok(near[3] > 60 && near[3] <= 128, "가장자리 그림자 " + near);
    assert.ok(middle[3] > 0 && middle[3] < near[3], "흐려지는 그림자 " + middle);
    assert.ok(far[3] <= 2, "여백 끝 " + far);
    assert.deepEqual(near.slice(0, 3), [0, 0, 0]);
    await lab.command("undo");
    assert.equal(compare(await lab.pixels(), before).count, 0);
  });
  await check("흐림이 0인 그림자도 적용된다", async () => {
    await lab.open(painted(60, 40, pattern));
    await lab.tool("Shadow");
    const range = await lab.option("Shadow.blur", 0).then(() => true, () => false);
    if (!range) return;
    await lab.option("Shadow.opacity", 100);
    await lab.call("image.effect.apply", { id: "", values: {} });
    const after = await lab.pixels();
    assert.deepEqual(at(after, after.width - 1, after.height - 1), [0, 0, 0, 255]);
  });
  await check("4K 그림에서 큰 흐림을 그려도 한 번 갱신이 0.6초를 넘지 않는다", async () => {
    await lab.open(painted(3840, 2160, (x, y) => [x & 255, y & 255, (x + y) & 255, 255]));
    await lab.pixels();
    await lab.tool("Blur");
    await lab.drag([[100, 100], [1000, 800]], { release: false });
    const start = performance.now();
    for (const [x, y] of [[3000, 1800], [3600, 2000], [3700, 2050]]) {
      await lab.call("image.pointer", { events: [{ kind: "move", x, y }] });
      await lab.call("image.frame");
    }
    const each = (performance.now() - start) / 3;
    await lab.call("image.pointer", { events: [{ kind: "cancel" }] });
    console.log("  큰 흐림 갱신 평균 " + Math.round(each) + "ms");
    assert.ok(each < 600, Math.round(each) + "ms");
  });
} finally { await lab.close(); }
