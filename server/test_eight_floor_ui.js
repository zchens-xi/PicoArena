"use strict";

// Run: node --test test_eight_floor_ui.js
// Exercise the dashboard's actual world-map input handlers with CSS-scaled
// pointer events and the same input surface as the responsive canvas.
const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const path = require("node:path");
const { test } = require("node:test");
const vm = require("node:vm");

const dashboard = readFileSync(path.join(__dirname, "dashboard.html"), "utf8");
function section(first, last) {
  const start = dashboard.indexOf("  function " + first + "(");
  const end = dashboard.indexOf("  function " + last + "(", start + 1);
  assert.ok(start >= 0 && end > start, "dashboard production handler range missing");
  return dashboard.slice(start, end);
}
function fn(name) {
  let start = dashboard.indexOf("  function " + name + "(");
  if (start < 0) start = dashboard.indexOf("  async function " + name + "(");
  assert.ok(start >= 0, "dashboard production function missing: " + name);
  let depth = 0;
  for (let p = dashboard.indexOf("{", start); p < dashboard.length; p++) {
    if (dashboard[p] === "{") depth++;
    else if (dashboard[p] === "}" && --depth === 0) return dashboard.slice(start, p + 1);
  }
  throw new Error("unbalanced function " + name);
}
const liveCode = [
  section("rectangularEightLayout", "refreshSidelineEight"),
  section("updateSidelineEightDimensions", "grabSidelineEight"),
  section("floorEdgeSide", "fitSidelineFloor"),
].join("\n");
const fixture = `
  const SIDELINE_COURT_MID_Z = 1.55;
  function roomCourtWorld(width, length) {
    const near = SIDELINE_COURT_MID_Z - length / 2;
    return [[-width / 2, 0, near], [width / 2, 0, near],
      [width / 2, 0, near + length], [-width / 2, 0, near + length]];
  }
  const sidelineFloorCorners = roomCourtWorld(4, 5.5);
  const fields = Object.fromEntries(Object.entries({
    sidelineEightWidth: 4, sidelineEightLength: 5.5,
    sidelineEightHeight: 1.5, sidelineEightFov: 61,
    sidelineEightMeasured: "true",
  }).map(([id, value]) => [id, {value: String(value), checked: true, checkValidity: () => true}]));
  const $ = id => fields[id];
  const inputs = Array.from({length: 4}, (_, i) => [0, 2].map(axis => ({
    dataset: {eightWorldIndex: String(i), eightWorldAxis: String(axis)},
  }))).flat();
  const document = {querySelectorAll: () => inputs};
  const clamp = (v, lo, hi) => Math.max(lo, Math.min(v, hi));
  const world = sidelineFloorCorners.map(p => [...p]);
  const draft = {world, customWorld: false, heightConfirmed: true, observed: [[.1,.2]]};
  const sidelineEightDraft = draft;
  const isCurrentSidelineEight = d => d === draft;
  const refreshSidelineEight = () => {};
`;

test("CSS-scaled floor-map drag changes only its own metric X/Z coordinate", () => {
  vm.runInNewContext(liveCode + fixture + `
    let pointerCapture = 0;
    const canvas = {width: 460, height: 230,
      getBoundingClientRect: () => ({left: 30, top: 60, width: 230, height: 115}),
      setPointerCapture: id => { pointerCapture = id; }};
    const view = eightWorldCamera(canvas, world);
    const [x, y] = eightWorldScreen(view, world[1]);
    const evt = (x, y) => ({currentTarget: canvas,
      clientX: 30 + x / 2, clientY: 60 + y / 2, pointerId: 7, button: 0,
      preventDefault() {}});
    grabEightWorld(evt(x, y));
    assert.equal(pointerCapture, 7);
    assert.equal(draft.worldDrag.index, 1);
    moveEightWorld(evt(x + .8 * view.scale, y - .7 * view.scale));
    assert.equal(world[1][0], 2.8);
    assert.equal(world[1][1], 0);
    assert.equal(world[1][2], -.5);
    assert.equal(JSON.stringify([world[0], world[2], world[3]]),
      JSON.stringify([sidelineFloorCorners[0], sidelineFloorCorners[2], sidelineFloorCorners[3]]));
    assert.equal(draft.customWorld, true);
    assert.equal(draft.heightConfirmed, false);
    assert.equal(draft.observed.length, 0);
    assert.equal(inputs[2].value, "2.8");
    assert.equal(inputs[3].value, "-0.5");
    assert.equal(validEightFloorWorld(world), true);
    assert.equal(isRectangularEightLayout(world), false);
    fields.sidelineEightFov.value = "66";
    fields.sidelineEightHeight.value = "1.7";
    updateSidelineEightDimensions();
    assert.equal(draft.fov, 66);
    assert.equal(draft.heightM, 1.7);
    assert.equal(draft.world[1][0], 2.8);
    assert.equal(draft.world[1][2], -.5);
  `, {assert});
});

test("precise world inputs reject crossing, retain shape, and can restore measured defaults", () => {
  vm.runInNewContext(liveCode + fixture + `
    // Two exact numeric edits overlap point 1 with point 2.
    changeEightWorldField({currentTarget: {...inputs[0], valueAsNumber: 2}});
    assert.equal(validEightFloorWorld(draft.world), false);
    changeEightWorldField({currentTarget: {...inputs[0], valueAsNumber: -2.15}});
    changeEightWorldField({currentTarget: {...inputs[1], valueAsNumber: -1.2}});
    assert.equal(validEightFloorWorld(draft.world), true);
    assert.equal(draft.world[0][0], -2.15);
    assert.equal(draft.world[0][2], -1.2);
    assert.equal(draft.world[1][2], -1.2);
    assert.equal(isRectangularEightLayout(draft.world), false);
    restoreEightRectangle();
    assert.equal(isRectangularEightLayout(draft.world), true);
    assert.equal(JSON.stringify(draft.world), JSON.stringify(sidelineFloorCorners));
    assert.equal(draft.heightConfirmed, false);
  `, {assert});
});

test("yellow top group is a shared-height guide, re-click redoes a marked point, and save stays auto", () => {
  const code = [
    liveCode,
    fn("eightVector"),
    fn("solveCalibration"), fn("calibrationPoint"), fn("cameraCoordinates"), fn("floorEdgeSide"),
    fn("fitSidelineFloor"), fn("vecDot"), fn("vecCross"), fn("vecNorm"),
    fn("refreshSidelineEight"), fn("moveSidelineEight"), fn("takeSidelineEightObservation"),
  ].join("\n");
  const context = {assert};
  vm.createContext(context);
  vm.runInContext(code + `
    const elements = new Map();
    function $el(id) {
      if (!elements.has(id)) elements.set(id,
        {disabled: false, textContent: "", hidden: false, open: false, checked: true, value: ""});
      return elements.get(id);
    }
    const $ = $el;
    const document = {querySelectorAll: () => []};
    const roomState = null;
    const sidelineFloorCorners = [[-2, 0, -1.5], [2, 0, -1.5], [2, 0, 4], [-2, 0, 4]];
    function roomCourtWorld(width, length) {
      const near = 1.55 - length / 2;
      return [[-width / 2, 0, near], [width / 2, 0, near],
        [width / 2, 0, near + length], [-width / 2, 0, near + length]];
    }
    const world = roomCourtWorld(4, 5.5);
    const draft = {
      width: 1280, height: 720, cameraKey: "k", roomCode: "4829", anchorId: "",
      fov: 65, heightM: 1.5, heightConfirmed: true, customWorld: false,
      bottom: [[.83, .86], [.67, .52], [.33, .52], [.17, .86]],
      world, observed: [], badTop: [], measuring: false, saving: false,
      drag: null, worldDrag: null, guideMatrix: null, top: [],
    };
    const sidelineEightDraft = draft;
    const isCurrentSidelineEight = d => d === draft;
    const sidelineEditorCanvas = () => ({toggleAttribute() {}});
    function sidelineMessage() {}
    function sidelineFloorPointer(event) {
      return {rect: {w: draft.width, h: draft.height}, point: event.point};
    }
    const clamp = (v, lo, hi) => Math.max(lo, Math.min(v, hi));

    refreshSidelineEight();
    assert.equal(draft.top.length, 4);
    assert.ok(draft.guideMatrix);
    draft.top.forEach(p => assert.ok(p && p.every(n => Number.isFinite(n) && n >= 0 && n <= 1)));
    const before = draft.top.map(p => [...p]);
    const beforeHeight = draft.heightM;

    // Dragging one yellow top handle changes the shared guide height and moves all four.
    draft.drag = {id: 5, index: 4, pointer: [.5, .5], origin: [...draft.top[0]]};
    moveSidelineEight({pointerId: 5, point: [.5, .42]});
    assert.notEqual(draft.heightM, beforeHeight);
    draft.top.forEach((p, i) => assert.notDeepEqual(p, before[i]));
    draft.drag = null;

    // With four top points recorded, clicking a red-marked point removes it for re-picking.
    draft.measuring = true;
    draft.observed = [[.2, .2], [.8, .2], [.8, .6], [.2, .6]];
    draft.badTop = [2];
    takeSidelineEightObservation({pointerType: "mouse", point: [.5, .4]});
    assert.equal(draft.observed.length, 4);
    takeSidelineEightObservation({pointerType: "mouse", point: [.79, .61]});
    assert.equal(draft.observed.length, 3);
    assert.equal(draft.badTop.length, 0);
    takeSidelineEightObservation({pointerType: "mouse", point: [.3, .3]});
    assert.equal(draft.observed.length, 4);
  `, context);
  const saveSource = fn("saveSidelineEight");
  assert.ok(!/\bhorizontalFovDeg\s*:/.test(saveSource), "save must not send a manual FOV");
  assert.ok(!/\bheightM\s*:/.test(saveSource), "save must not send a manual height");
});

test("saved calibration retains its measured floor corners", () => {
  vm.runInNewContext(fn("savedSidelineFloorWorld") + `
    const points = [[-1.2, 0, -.6], [1.7, 0, -.6], [1.35, 0, 2.1], [-1.1, 0, 2.1]];
    const calibration = {method: "4-point-floor", floorXZ: points.map(p => [p[0], p[2]])};
    assert.deepEqual(savedSidelineFloorWorld(calibration), points);
    assert.deepEqual(savedSidelineFloorWorld({measurement: {floorXZ: calibration.floorXZ}}), points);
    assert.equal(savedSidelineFloorWorld({method: "4-point-floor", matrix: []}), null);
  `, {assert});
});
