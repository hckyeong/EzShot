import assert from "node:assert/strict";
import { access, mkdir, readFile, readdir, rename, rmdir, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { content, openLab, sample, workspace } from "./video-lab.mjs";

const lab = await openLab("video-projects-rust");
// 이전 편집본 목록만 받습니다.
const projects = async () => (await lab.call("video.projects")).projects;

try {
  assert.deepEqual(await projects(), []);
  let state = await lab.call("video.import", { paths: [sample("silent"), sample("embedded")] });
  const silent = state.assets.find(asset => asset.name === "silent").id, embedded = state.assets.find(asset => asset.name === "embedded").id;
  await lab.call("video.insert", { assetId: silent, at: 0 });
  await lab.command("split", { at: 2 });
  await lab.command("addEffect", { kind: "Mosaic", start: 0, end: 1, x: 10, y: 10, width: 40, height: 40 });
  const first = await lab.command("seek", { at: 1.5 });
  const began = Date.now();
  state = await lab.call("video.new");
  assert.equal(state.clips.length, 0);
  await lab.call("video.new");
  let list = await projects();
  assert.equal(list.length, 1, "빈 편집본은 보관하지 않아야 합니다.");
  const { savedAt, ...summary } = list[0];
  assert.deepEqual(summary, { id: first.projectId, duration: 5, clipCount: 2, effectCount: 1, width: 320, height: 240, thumbnailAssetId: silent });
  assert.match(savedAt, /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z$/);
  assert.ok(Math.abs(Date.parse(savedAt) - began) < 10_000, savedAt);

  await lab.call("video.insert", { assetId: embedded, at: 0 });
  const second = await lab.command("visibility", { id: (await lab.call("video.state")).tracks[0].id, value: false });
  await lab.call("video.source", { assetId: silent });
  state = await lab.call("video.openProject", { id: first.projectId });
  assert.deepEqual(content(state), content(first));
  assert.equal(state.position, 1.5);
  assert.equal(state.sourceMode, false);
  assert.deepEqual([state.canUndo, state.canRedo, state.selection.clipIds.length], [false, false, 0]);
  assert.ok(state.revision > second.revision, "가렌더가 새 편집본을 그리도록 세대가 늘어야 합니다.");
  list = await projects();
  assert.deepEqual(list.map(item => item.id), [second.projectId], "열린 편집본은 빼고 방금 편집하던 것을 보여야 합니다.");
  state = await lab.call("video.openProject", { id: second.projectId });
  assert.deepEqual(content(state), content(second));
  assert.deepEqual((await projects()).map(item => item.id), [first.projectId]);
  assert.deepEqual(content(await lab.call("video.openProject", { id: second.projectId })), content(second), "이미 열린 편집본");
  console.log("통과: 보관·목록·열기·서로 바꿔 열기·새 이력");

  await assert.rejects(lab.call("video.openProject", { id: "00000000-0000-4000-8000-000000000000" }), /찾을 수 없습니다/);
  await assert.rejects(lab.call("video.openProject", { id: "../current-project" }), /식별자/);
  const folder = await workspace(lab.root, "Projects");
  const damaged = "11111111-1111-4111-8111-111111111111", renamed = "22222222-2222-4222-8222-222222222222";
  await writeFile(join(folder, damaged + ".json"), "{ 손상");
  await writeFile(join(folder, renamed + ".json"), await readFile(join(folder, first.projectId + ".json")));
  await writeFile(join(folder, "메모.json"), "{}");
  assert.deepEqual((await projects()).map(item => item.id), [first.projectId]);
  for (const id of [damaged, renamed]) await assert.rejects(lab.call("video.openProject", { id }));
  assert.deepEqual(content(await lab.call("video.state")), content(second), "열기에 실패하면 편집하던 내용이 그대로여야 합니다.");
  await access(join(folder, damaged + ".json"));
  const current = await workspace(lab.root, "current-project.json");
  await rename(current, current + ".aside");
  await mkdir(current);
  for (const [method, args] of [["video.openProject", { id: first.projectId }], ["video.new", {}]]) {
    await assert.rejects(lab.call(method, args));
    state = await lab.call("video.state");
    assert.equal(state.projectId, second.projectId, method + " 저장에 실패하면 편집본을 바꾸지 않아야 합니다.");
    assert.deepEqual(content(state), content(second));
  }
  await rmdir(current);
  await rename(current + ".aside", current);
  assert.deepEqual((await projects()).map(item => item.id), [first.projectId]);
  console.log("통과: 없는 편집본·손상된 파일·다른 파일은 목록에서 빼고, 실패하면 현재 편집본 유지");

  state = await lab.restart();
  assert.deepEqual(content(state), content(second));
  assert.deepEqual((await projects()).map(item => item.id), [first.projectId]);
  await lab.call("video.deleteAssets", { ids: [silent], confirmed: true });
  list = await projects();
  assert.deepEqual(list.map(item => [item.id, item.clipCount, item.effectCount, item.thumbnailAssetId]), [[first.projectId, 0, 1, null]]);
  state = await lab.call("video.openProject", { id: first.projectId });
  assert.deepEqual([state.clips.length, state.effects.length], [0, 1], "지운 원본은 빼고 열어야 합니다.");
  console.log("통과: 다시 연 앱에서 목록 유지·지운 원본 정리");

  const names = await readdir(folder);
  assert.ok(names.includes(second.projectId + ".json"));
  state = await lab.restart(async () => {
    const marker = await workspace(lab.root, "windows-session.json");
    const session = JSON.parse(await readFile(marker, "utf8"));
    await writeFile(marker, JSON.stringify({ ...session, BootIdentity: "이전 부팅" }));
  });
  assert.equal(state.clips.length + state.effects.length, 0);
  assert.deepEqual(await projects(), []);
  assert.deepEqual((await readdir(folder)).toSorted(), ["메모.json"], "보관한 편집본만 지워야 합니다.");
  console.log("통과: Windows를 다시 켜면 보관한 편집본 비우기");
} finally { await lab.close(); }
