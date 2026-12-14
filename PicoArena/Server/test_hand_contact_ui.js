"use strict";

const {test} = require("node:test");
const assert = require("node:assert/strict");
const {readFileSync} = require("node:fs");
const vm = require("node:vm");
const path = require("node:path");
const html = readFileSync(path.join(__dirname, "dashboard.html"), "utf8");

function declaration(name) {
  const start = html.indexOf("  function " + name + "(");
  assert.ok(start >= 0);
  return html.slice(start, html.indexOf("\n  }", start) + 4);
}

const context = vm.createContext({});
for (const name of ["solveCalibration", "quatRotate", "vecAdd", "vecSub", "validContact", "fitHandContact"])
  vm.runInContext(declaration(name), context);

const tip = [.04, -.075, .095];
function sample(axis, degrees, pivot = [1.24, .04, -2.31]) {
  const angle = degrees * Math.PI / 360;
  const rotation = [...axis.map(n => n*Math.sin(angle)), Math.cos(angle)];
  const offset = context.quatRotate(rotation, tip);
  // The current wire protocol transmits whole centimetres.
  const position = pivot.map((v, i) => Math.round((v - offset[i])*100)/100);
  return {position, rotation};
}
const x = [1,0,0], z = [0,0,1];
const poses = [sample(x,0), sample(x,50), sample(z,55), sample(z,-50)];

test("fits a fixed contact on a rotating, centimetre-quantized controller", () => {
  const result = context.fitHandContact(poses);
  assert.ok(result && Math.hypot(...result.map((v,i) => v-tip[i])) < .012);
});

test("rejects a single rotation axis and a slipping contact", () => {
  assert.equal(context.fitHandContact([0,40,80,120].map(a => sample(x,a))), null);
  assert.equal(context.fitHandContact([...poses.slice(0,3), sample(z,-50,[1.38,.04,-2.31])]), null);
});
