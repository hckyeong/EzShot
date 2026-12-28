import assert from "node:assert/strict";
import { join } from "node:path";
import { openLab, sample } from "./video-lab.mjs";

const lab = await openLab("video-filters-rust");
const area = { x: 200, y: 120, width: 240, height: 160 };

// 두 그림에서 영역 안과 밖의 달라진 픽셀 비율과 평균 차이를 구합니다.
function difference(first, second, width, [left, top, right, bottom], tolerance = 0) {
  const inside = { count: 0, changed: 0, total: 0 }, outside = { count: 0, changed: 0, total: 0 };
  for (let offset = 0; offset < first.length; offset += 4) {
    const x = offset / 4 % width, y = Math.floor(offset / 4 / width);
    const group = x >= left && x < right && y >= top && y < bottom ? inside : outside;
    const gap = Math.max(...[0, 1, 2].map(channel => Math.abs(first[offset + channel] - second[offset + channel])));
    group.count++; group.total += gap;
    if (gap > tolerance) group.changed++;
  }
  return { inside: inside.changed / inside.count, outside: outside.changed / outside.count, near: inside.total / inside.count, far: outside.total / outside.count };
}

try {
  await lab.call("video.preferences", { divisor: 1 });
  let state = await lab.call("video.import", { paths: [sample("embedded")] });
  state = await lab.call("video.insert", { assetId: state.assets[0].id, at: 0 });
  const width = state.canvas.width, bounds = [area.x, area.y, area.x + area.width, area.y + area.height];
  const original = await lab.pixels(1);
  for (const kind of ["Mosaic", "Blur"]) {
    await lab.command("addEffect", { kind, start: 0, end: 5, ...area, style: { strength: 24 } });
    const covered = await lab.pixels(1), change = difference(original, covered, width, bounds);
    assert.ok(change.near > 5, `${kind}: 가린 영역의 픽셀이 바뀌어야 합니다 ${JSON.stringify(change)}`);
    assert.equal(change.outside, 0, `${kind}: 바깥은 그대로여야 합니다`);
    const path = join(lab.root, kind + ".mp4");
    await lab.call("video.export", { path, bitrate: 40_000_000 });
    await lab.call("video.new");
    state = await lab.call("video.import", { paths: [path] });
    await lab.call("video.insert", { assetId: state.assets.find(asset => asset.name === kind).id, at: 0 });
    const saved = await lab.pixels(1);
    const same = difference(covered, saved, width, bounds), moved = difference(original, saved, width, bounds);
    assert.ok(same.near < 4 && same.far < 6, `${kind}: 저장한 영상이 미리보기와 같아야 합니다 ${JSON.stringify(same)}`);
    assert.ok(moved.near > same.near * 3, `${kind}: 저장한 영상도 가려져야 합니다 ${JSON.stringify(moved)}`);
    console.log(`통과: ${kind} — 가린 영역만 변경(평균 ${change.near.toFixed(1)})·MP4도 같은 그림(평균 차이 ${same.near.toFixed(2)})`);
    await lab.call("video.new");
    await lab.call("video.insert", { assetId: state.assets.find(asset => asset.name === "embedded").id, at: 0 });
  }
} finally { await lab.close(); }
