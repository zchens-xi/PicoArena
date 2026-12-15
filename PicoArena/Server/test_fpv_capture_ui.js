"use strict";

// Run with node --test test_fpv_capture_ui.js. No headset or screen-share prompt needed.
const { test } = require("node:test");
const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const html = readFileSync(path.join(__dirname, "dashboard.html"), "utf8");
function section(start, end) {
  const a = html.indexOf(start), b = html.indexOf(end, a + 1);
  assert.ok(a >= 0 && b > a);
  return html.slice(a, b);
}

function stream() {
  const track = new EventTarget();
  track.readyState = "live";
  track.stop = () => { track.readyState = "ended"; };
  return {track, getTracks: () => [track], getVideoTracks: () => [track]};
}

function director() {
  const calls = [];
  const elements = new Map();
  const context = vm.createContext({
    $: id => {
      if (!elements.has(id)) elements.set(id, {classList: {toggle() {}}});
      return elements.get(id);
    },
    window: {isSecureContext: true}, navigator: {mediaDevices: {}},
    watchPlayerId: "A", offsetClientId: "A", offsetRoomCode: "1234",
    broadcastOnly: false, panel: false, offsetPreviewActive: () => context.panel,
    showToast() {}, getDeviceInfo: id => ({id, role: "player"}),
    syncMainFpvStream() {}, syncWallTiles() {}, renderDevicesPanel() {}, updateHUD() {},
    lastFpvWatchKey: "", lastFpvWatchSentAt: 0, performance: {now: () => 10000},
    roomState: null, fpvOutput: false, getWallFeedItems: () => [{id:"A"}, {id:"B"}],
    fetch: async (_, options) => calls.push(JSON.parse(options.body)),
    calls, wallTiles: new Map(), mainFpvState: {id:"A"}, mainFpvSource: () => "main",
    wallFpvSource: () => "wall",
  });
  vm.runInContext([
    section("  const displayCaptures =", "  let pinnedFpvPlayer"),
    section("  function updateCaptureButtons(", "  async function syncOffsetNativeCast("),
    section("  function syncFpvWatchDemand(", "  function syncMainFpvStream("),
    section("  function currentFirstSource(", "  function firstPersonSlate("),
    "this.closePanel = () => releaseCapture(alignmentCapture);",
  ].join("\n"), context);
  context.pick = async (source, panel = false) => {
    context.navigator.mediaDevices.getDisplayMedia = async options => {
      assert.equal(options.audio, false);
      return source;
    };
    await context.startDisplayCapture(panel);
  };
  return context;
}

test("two shares survive switching, replacement, late ended events and independent stops", async () => {
  const d = director(), a = stream(), b = stream(), next = stream();
  await d.pick(a);
  d.watchPlayerId = "B";
  assert.ok(!d.fpvSelection().capture);
  await d.pick(b);
  d.syncFpvWatchDemand();
  assert.deepEqual(d.calls, []);
  d.watchPlayerId = "A";
  assert.equal(d.fpvSelection().capture, a);
  await d.pick(next);
  assert.equal(a.track.readyState, "ended");
  a.track.dispatchEvent(new Event("ended"));
  assert.equal(d.fpvSelection().capture, next);
  b.track.dispatchEvent(new Event("ended"));
  assert.equal(d.fpvSelection().capture, next);
  d.syncFpvWatchDemand();
  assert.deepEqual(d.calls, [{ids: ["B"], level: 1}]);
  d.releaseAllCaptures();
  assert.equal(next.track.readyState, "ended");
  assert.ok(!d.fpvSelection().capture);
});

test("cancel and a changed selection while the picker is open preserve the previous source", async () => {
  const d = director(), a = stream(), stale = stream();
  await d.pick(a);
  d.navigator.mediaDevices.getDisplayMedia = async () => { throw {name: "NotAllowedError"}; };
  await d.startDisplayCapture();
  const request = d.pick(stale);
  d.watchPlayerId = "B";
  await request;
  assert.equal(stale.track.readyState, "ended");
  assert.ok(!d.fpvSelection().capture);
  d.watchPlayerId = "A";
  assert.equal(d.fpvSelection().capture, a);
});

test("temporary calibration share is isolated from the program, even for the same player", async () => {
  const d = director(), a = stream(), calibration = stream();
  await d.pick(a);
  d.wallTiles.set("A", {});
  d.panel = true;
  assert.equal(d.fpvSelection().capture, a);
  await d.pick(calibration, true);
  assert.equal(d.fpvSelection().capture, calibration);
  assert.equal(d.currentFirstSource(), "wall");
  d.closePanel();
  d.panel = false;
  assert.equal(calibration.track.readyState, "ended");
  assert.equal(d.fpvSelection().capture, a);
  assert.equal(a.track.readyState, "live");
});

function systemCastHarness() {
  const src = section("  async function syncOffsetNativeCast() {", "  function syncFpvWatchDemand(");
  const posted = [];
  const toasts = [];
  const state = {
    response: {ok: true, consentPending: true, consentFailed: false},
    error: null,
  };
  const context = vm.createContext({
    performance: {now: () => 0},
    offsetNativeCast: {id: "A", ip: "10.0.0.9", panel: false, nextAt: 0, notified: false},
    watchPlayerId: "A",
    offsetClientId: "A",
    displayCaptures: new Map(),
    offsetPreviewActive: () => false,
    getDeviceInfo: () => ({id: "A", ip: "10.0.0.9", device: "PICO"}),
    $: () => ({disabled: false}),
    showToast: message => toasts.push(message),
    refreshDevices: async () => {},
    api: async (method, url, body) => {
      posted.push({method, url, body});
      if (state.error) throw state.error;
      return state.response;
    },
    posted,
    toasts,
    state,
  });
  vm.runInContext(src + "\nthis.runSync = async () => { await syncOffsetNativeCast(); };", context);
  return context;
}

test("direct cast asks the server to attach the headset's own cast service", async () => {
  const h = systemCastHarness();
  await h.runSync();
  assert.equal(h.posted.length, 1);
  assert.equal(h.posted[0].method, "POST");
  assert.equal(h.posted[0].url, "/api/fpv/A/systemcast");
  assert.deepEqual(JSON.parse(JSON.stringify(h.posted[0].body)), {ip: "10.0.0.9"});
  assert.ok(h.toasts[0].includes("允许"), "the wearer must be told to allow the cast on the headset");

  h.offsetNativeCast.nextAt = 0;
  h.state.response = {ok: true, consentFailed: true, consentError: "头显里上一路投屏还没结束"};
  await h.runSync();
  assert.equal(h.posted[1].method, "GET", "timer must never re-request consent");
  assert.ok(h.toasts[1].includes("还没结束"), "a rejected request must surface the headset's own reason");

  h.offsetNativeCast.nextAt = 0;
  h.state.error = Object.assign(new Error("未发现该头显的系统投屏服务"), {status: 502});
  await h.runSync();
  assert.ok(h.toasts[2].includes("投至浏览器"), "an unreachable cast service must point at the headset setting");
});

test("direct cast is skipped while a browser share is already bound", async () => {
  const h = systemCastHarness();
  h.displayCaptures.set("A", {});
  await h.runSync();
  assert.equal(h.posted.length, 0);
});
