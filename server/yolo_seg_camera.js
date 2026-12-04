/*
 * PicoArena Offline Browser YOLO11n-seg Engine (WebGPU / WASM)
 *
 * Powers two sideline camera capabilities 100% offline (zero CDN, zero Python runtime):
 *   1. Markerless 8-second automatic 6DoF + FOV + latency calibration
 *      (extracts robust head-crown & foot-contact 2D anchors per frame).
 *   2. Real-time depth-aware per-player human foreground occlusion
 *      (renders feathered person instance masks via destination-out in painter's order).
 */
(function (global) {
  "use strict";

  const INPUT_W = 512;
  const INPUT_H = 288;
  const PROTO_W = 128;
  const PROTO_H = 72;
  const NUM_ANCHORS = 3024;
  const NUM_MASK_COEFFS = 32;
  const PERSON_CHANNEL = 4;
  const COEFF_OFFSET = 84;
  const PROTO_AREA = PROTO_W * PROTO_H;

  function clamp(v, lo, hi) {
    return v < lo ? lo : (v > hi ? hi : v);
  }

  function smoothstep(edge0, edge1, x) {
    const t = clamp((x - edge0) / (edge1 - edge0), 0, 1);
    return t * t * (3 - 2 * t);
  }

  function boxIoU(a, b) {
    const ix1 = Math.max(a.x1, b.x1);
    const iy1 = Math.max(a.y1, b.y1);
    const ix2 = Math.min(a.x2, b.x2);
    const iy2 = Math.min(a.y2, b.y2);
    const iw = Math.max(0, ix2 - ix1);
    const ih = Math.max(0, iy2 - iy1);
    const inter = iw * ih;
    if (inter <= 0) return 0;
    const areaA = Math.max(1e-6, (a.x2 - a.x1) * (a.y2 - a.y1));
    const areaB = Math.max(1e-6, (b.x2 - b.x1) * (b.y2 - b.y1));
    return inter / (areaA + areaB - inter);
  }

  function loadScriptOnce(url) {
    return new Promise((resolve, reject) => {
      if (global.ort) {
        resolve(global.ort);
        return;
      }
      const existing = document.querySelector(`script[data-yolo-ort="${url}"]`);
      if (existing) {
        existing.addEventListener("load", () => resolve(global.ort), { once: true });
        existing.addEventListener("error", () => reject(new Error(`无法加载 ${url}`)), { once: true });
        return;
      }
      const script = document.createElement("script");
      script.src = url;
      script.async = true;
      script.dataset.yoloOrt = url;
      script.onload = () => {
        if (global.ort) resolve(global.ort);
        else reject(new Error("onnxruntime-web 加载后未暴露 window.ort"));
      };
      script.onerror = () => reject(new Error(`无法加载离线推理脚本 ${url}`));
      document.head.appendChild(script);
    });
  }

  class YoloSegCameraEngine {
    constructor(options = {}) {
      this.ortUrl = options.ortUrl || "/vendor/yolo/ort.all.min.js";
      this.wasmPaths = options.wasmPaths || "/vendor/yolo/";
      this.modelUrl = options.modelUrl || "/vendor/yolo/yolo11n-seg.onnx";
      this.session = null;
      this.backend = "";
      this.loadingPromise = null;
      this.busy = false;
      this.lastInferMs = 0;

      // Reusable preprocessing buffers (zero per-frame heap churn)
      this._prepCanvas = document.createElement("canvas");
      this._prepCanvas.width = INPUT_W;
      this._prepCanvas.height = INPUT_H;
      this._prepCtx = this._prepCanvas.getContext("2d", { willReadFrequently: true });
      this._inputBuf = new Float32Array(3 * INPUT_W * INPUT_H);

      // Reusable pool of up to 8 per-person mask canvases (128x72)
      this._maskPool = Array.from({ length: 8 }, () => {
        const cv = document.createElement("canvas");
        cv.width = PROTO_W;
        cv.height = PROTO_H;
        const ctx = cv.getContext("2d", { willReadFrequently: false });
        const img = ctx.createImageData(PROTO_W, PROTO_H);
        return { canvas: cv, ctx, img };
      });
    }

    isReady() {
      return Boolean(this.session);
    }

    async init(onStatus) {
      if (this.session) return this.backend;
      if (this.loadingPromise) return this.loadingPromise;

      this.loadingPromise = (async () => {
        if (onStatus) onStatus("正在加载本地离线 ONNX Runtime…");
        const ort = await loadScriptOnce(this.ortUrl);
        ort.env.wasm.wasmPaths = this.wasmPaths;
        // Single-threaded SIMD WASM works without COOP/COEP headers (preserves PICO Cast iframes)
        ort.env.wasm.numThreads = 1;
        ort.env.wasm.simd = true;

        const providersToTry = [];
        if (typeof navigator !== "undefined" && navigator.gpu) {
          providersToTry.push(["webgpu", "wasm"]);
        }
        providersToTry.push(["wasm"]);

        let lastErr = null;
        for (const eps of providersToTry) {
          const label = eps[0] === "webgpu" ? "WebGPU 核显加速" : "WASM SIMD";
          if (onStatus) onStatus(`正在初始化 YOLO11n-seg (${label})…`);
          try {
            const sess = await ort.InferenceSession.create(this.modelUrl, {
              executionProviders: eps,
              graphOptimizationLevel: "all",
            });
            this.session = sess;
            this.backend = eps[0] === "webgpu" ? "WebGPU" : "WASM";
            // Quick warm-up inference so first live frame has no shader-compile spike
            if (onStatus) onStatus(`YOLO11n-seg 预热中 (${this.backend})…`);
            const dummy = new ort.Tensor("float32", this._inputBuf, [1, 3, INPUT_H, INPUT_W]);
            await sess.run({ images: dummy });
            return this.backend;
          } catch (err) {
            lastErr = err;
            console.warn(`YOLO11n-seg init failed on [${eps.join(",")}]:`, err);
          }
        }
        this.loadingPromise = null;
        throw lastErr || new Error("YOLO11n-seg 初始化失败");
      })();

      try {
        return await this.loadingPromise;
      } catch (err) {
        this.loadingPromise = null;
        throw err;
      }
    }

    /**
     * Run YOLO11n-seg on the current frame of `videoEl`.
     * Captures exact `tFrameMs = performance.now()` BEFORE inference so latency
     * measurements are unaffected by inference time.
     *
     * @returns {Promise<{tFrameMs:number, inferMs:number, videoW:number, videoH:number, persons:Array}>|null}
     */
    async segmentVideo(videoEl, options = {}) {
      if (!this.session || this.busy) return null;
      if (!videoEl || videoEl.readyState < 2 || !videoEl.videoWidth || !videoEl.videoHeight) return null;

      this.busy = true;
      try {
        const vw = videoEl.videoWidth;
        const vh = videoEl.videoHeight;
        const confThresh = options.confThresh ?? 0.42;
        const iouThresh = options.iouThresh ?? 0.50;
        const maxPersons = Math.min(options.maxPersons ?? 6, this._maskPool.length);

        // Compute letterbox geometry (for 16:9 video: drawW=512, drawH=288, padX=0, padY=0)
        const scale = Math.min(INPUT_W / vw, INPUT_H / vh);
        const drawW = Math.round(vw * scale);
        const drawH = Math.round(vh * scale);
        const padX = Math.floor((INPUT_W - drawW) / 2);
        const padY = Math.floor((INPUT_H - drawH) / 2);

        // Snapshot frame timestamp right as pixels are read from video
        const tFrameMs = performance.now();
        const pCtx = this._prepCtx;
        if (padX > 0 || padY > 0) {
          pCtx.fillStyle = "#727272";
          pCtx.fillRect(0, 0, INPUT_W, INPUT_H);
        }
        pCtx.drawImage(videoEl, 0, 0, vw, vh, padX, padY, drawW, drawH);
        const rgba = pCtx.getImageData(0, 0, INPUT_W, INPUT_H).data;

        const planeSize = INPUT_W * INPUT_H;
        const buf = this._inputBuf;
        const inv255 = 1 / 255;
        for (let i = 0, p = 0; i < planeSize; i++, p += 4) {
          buf[i] = rgba[p] * inv255;
          buf[i + planeSize] = rgba[p + 1] * inv255;
          buf[i + planeSize * 2] = rgba[p + 2] * inv255;
        }

        const tStart = performance.now();
        const inputTensor = new global.ort.Tensor("float32", buf, [1, 3, INPUT_H, INPUT_W]);
        const outputs = await this.session.run({ images: inputTensor });
        const inferMs = performance.now() - tStart;
        this.lastInferMs = inferMs;

        const out0 = outputs.output0.data;
        const out1 = outputs.output1.data;

        // 1. Person-only confidence filter (COCO class 0 == channel 4)
        const candidates = [];
        const personBase = PERSON_CHANNEL * NUM_ANCHORS;
        for (let a = 0; a < NUM_ANCHORS; a++) {
          const score = out0[personBase + a];
          if (score < confThresh) continue;
          const cx = out0[a];
          const cy = out0[NUM_ANCHORS + a];
          const bw = out0[2 * NUM_ANCHORS + a];
          const bh = out0[3 * NUM_ANCHORS + a];
          const x1 = clamp(cx - bw * 0.5, 0, INPUT_W);
          const y1 = clamp(cy - bh * 0.5, 0, INPUT_H);
          const x2 = clamp(cx + bw * 0.5, 0, INPUT_W);
          const y2 = clamp(cy + bh * 0.5, 0, INPUT_H);
          if (x2 - x1 < 8 || y2 - y1 < 16) continue;
          candidates.push({ a, score, x1, y1, x2, y2 });
        }

        candidates.sort((a, b) => b.score - a.score);
        const kept = [];
        for (const cand of candidates) {
          let suppressed = false;
          for (const prev of kept) {
            if (boxIoU(cand, prev) > iouThresh) {
              suppressed = true;
              break;
            }
          }
          if (!suppressed) {
            kept.push(cand);
            if (kept.length >= maxPersons) break;
          }
        }

        // Source sub-rect in proto space corresponding to the active video area (excluding letterbox)
        const protoCropX = padX / 4;
        const protoCropY = padY / 4;
        const protoCropW = drawW / 4;
        const protoCropH = drawH / 4;

        // 2. Decode per-person segmentation masks + extract robust crown/foot anchors
        const persons = [];
        const coeffs = new Float32Array(NUM_MASK_COEFFS);
        for (let idx = 0; idx < kept.length; idx++) {
          const det = kept[idx];
          for (let k = 0; k < NUM_MASK_COEFFS; k++) {
            coeffs[k] = out0[(COEFF_OFFSET + k) * NUM_ANCHORS + det.a];
          }

          const px1 = clamp(Math.floor(det.x1 / 4), 0, PROTO_W - 1);
          const px2 = clamp(Math.ceil(det.x2 / 4), 0, PROTO_W - 1);
          const py1 = clamp(Math.floor(det.y1 / 4), 0, PROTO_H - 1);
          const py2 = clamp(Math.ceil(det.y2 / 4), 0, PROTO_H - 1);

          const poolSlot = this._maskPool[idx];
          const maskPixels = poolSlot.img.data;
          maskPixels.fill(0);

          const rowCount = new Int16Array(PROTO_H);
          const rowSumX = new Float32Array(PROTO_H);
          let totalMaskPx = 0;
          let sumX = 0;
          let sumY = 0;

          for (let py = py1; py <= py2; py++) {
            const rowOff = py * PROTO_W;
            for (let px = px1; px <= px2; px++) {
              const cellIdx = rowOff + px;
              let acc = 0;
              for (let k = 0; k < NUM_MASK_COEFFS; k++) {
                acc += coeffs[k] * out1[k * PROTO_AREA + cellIdx];
              }
              const prob = 1 / (1 + Math.exp(-acc));
              if (prob > 0.30) {
                const alpha = Math.round(smoothstep(0.32, 0.60, prob) * 255);
                const off = cellIdx * 4;
                maskPixels[off] = 255;
                maskPixels[off + 1] = 255;
                maskPixels[off + 2] = 255;
                maskPixels[off + 3] = alpha;
              }
              if (prob >= 0.48) {
                rowCount[py]++;
                rowSumX[py] += (px + 0.5);
                totalMaskPx++;
                sumX += (px + 0.5);
                sumY += (py + 0.5);
              }
            }
          }

          if (totalMaskPx < 12) continue;
          poolSlot.ctx.putImageData(poolSlot.img, 0, 0);

          // Find contiguous top & bottom rows (ignoring isolated 1-pixel specks)
          const minRowPx = totalMaskPx > 140 ? 2 : 1;
          let topRow = -1;
          for (let py = py1; py <= py2; py++) {
            if (rowCount[py] >= minRowPx && (py === py2 || rowCount[py + 1] >= 1)) {
              topRow = py;
              break;
            }
          }
          let botRow = -1;
          for (let py = py2; py >= py1; py--) {
            if (rowCount[py] >= minRowPx && (py === py1 || rowCount[py - 1] >= 1)) {
              botRow = py;
              break;
            }
          }
          if (topRow < 0 || botRow <= topRow) continue;

          const spanRows = botRow - topRow + 1;
          // Head crown: weighted horizontal center of the top ~8% band (2..4 rows)
          const crownBand = clamp(Math.round(spanRows * 0.08), 2, 4);
          let cSumX = 0, cCount = 0;
          for (let py = topRow; py < Math.min(botRow + 1, topRow + crownBand); py++) {
            cSumX += rowSumX[py];
            cCount += rowCount[py];
          }
          const crownPxX = cCount > 0 ? (cSumX / cCount) : (sumX / totalMaskPx);
          const crownPxY = topRow + 0.25;

          // Foot contact: weighted horizontal center of the bottom ~7% band (2..4 rows)
          const footBand = clamp(Math.round(spanRows * 0.07), 2, 4);
          let fSumX = 0, fCount = 0;
          for (let py = Math.max(topRow, botRow - footBand + 1); py <= botRow; py++) {
            fSumX += rowSumX[py];
            fCount += rowCount[py];
          }
          const footPxX = fCount > 0 ? (fSumX / fCount) : (sumX / totalMaskPx);
          const footPxY = botRow + 0.75;

          // Convert proto coordinates back to normalized video [0..1]x[0..1]
          const uCrown = clamp((crownPxX - protoCropX) / protoCropW, 0, 1);
          const vCrown = clamp((crownPxY - protoCropY) / protoCropH, 0, 1);
          const uFoot = clamp((footPxX - protoCropX) / protoCropW, 0, 1);
          const vFoot = clamp((footPxY - protoCropY) / protoCropH, 0, 1);

          const u1 = clamp((det.x1 - padX) / drawW, 0, 1);
          const v1 = clamp((det.y1 - padY) / drawH, 0, 1);
          const u2 = clamp((det.x2 - padX) / drawW, 0, 1);
          const v2 = clamp((det.y2 - padY) / drawH, 0, 1);
          const uCenter = clamp((sumX / totalMaskPx - protoCropX) / protoCropW, 0, 1);
          const vCenter = clamp((sumY / totalMaskPx - protoCropY) / protoCropH, 0, 1);

          persons.push({
            conf: det.score,
            bboxNorm: [u1, v1, u2, v2],
            centerNorm: [uCenter, vCenter],
            crown: [uCrown, vCrown],
            foot: [uFoot, vFoot],
            crownClipped: vCrown < 0.025,
            footClipped: vFoot > 0.965,
            areaRatio: totalMaskPx / Math.max(1, protoCropW * protoCropH),
            maskCanvas: poolSlot.canvas,
            maskSrcRect: [protoCropX, protoCropY, protoCropW, protoCropH],
            maskImgData: poolSlot.img.data,
          });
        }

        // Dispose GPU/WASM output tensors cleanly if supported
        if (typeof inputTensor.dispose === "function") inputTensor.dispose();
        if (outputs.output0 && typeof outputs.output0.dispose === "function") outputs.output0.dispose();
        if (outputs.output1 && typeof outputs.output1.dispose === "function") outputs.output1.dispose();

        return {
          tFrameMs,
          inferMs,
          videoW: vw,
          videoH: vh,
          persons,
        };
      } finally {
        this.busy = false;
      }
    }

    /**
     * Test whether normalized video point (u, v) falls inside a person's mask.
     */
    static maskHitAlpha(person, u, v) {
      if (!person || !person.maskImgData) return 0;
      const [cx, cy, cw, ch] = person.maskSrcRect;
      const px = clamp(Math.floor(cx + u * cw), 0, PROTO_W - 1);
      const py = clamp(Math.floor(cy + v * ch), 0, PROTO_H - 1);
      return person.maskImgData[(py * PROTO_W + px) * 4 + 3] || 0;
    }

    /**
     * Match detected YOLO-Seg person instances to calibrated 3D players.
     * Returns Map<playerId, personObj>.
     */
    static matchPersonsToPlayers(persons, playerProjections) {
      const matched = new Map();
      if (!persons || !persons.length || !playerProjections || !playerProjections.length) {
        return matched;
      }

      // Compute cost matrix between each player and each person detection
      const pairs = [];
      for (const proj of playerProjections) {
        const [uChest, vChest] = proj.chestUv;
        const uHead = proj.headUv ? proj.headUv[0] : uChest;
        const vHead = proj.headUv ? proj.headUv[1] : vChest;
        for (let pi = 0; pi < persons.length; pi++) {
          const person = persons[pi];
          const [u1, v1, u2, v2] = person.bboxNorm;
          const bw = Math.max(0.04, u2 - u1);
          const bh = Math.max(0.08, v2 - v1);
          // Expand box slightly to tolerate fast lateral dodges
          const inBox = (
            uChest >= u1 - bw * 0.28 && uChest <= u2 + bw * 0.28 &&
            vChest >= v1 - bh * 0.18 && vChest <= v2 + bh * 0.18
          );
          const dx = (uChest - person.centerNorm[0]) / bw;
          const dy = (vChest - person.centerNorm[1]) / bh;
          const distNorm = Math.hypot(dx, dy);
          if (!inBox && distNorm > 0.95) continue;

          // Bonus when projected chest or head lands directly on mask pixels
          const chestHit = YoloSegCameraEngine.maskHitAlpha(person, uChest, vChest) > 90;
          const headHit = YoloSegCameraEngine.maskHitAlpha(person, uHead, vHead) > 90;
          const score = distNorm - (chestHit ? 0.45 : 0) - (headHit ? 0.25 : 0);
          pairs.push({ playerId: proj.id, personIdx: pi, score });
        }
      }

      pairs.sort((a, b) => a.score - b.score);
      const usedPlayers = new Set();
      const usedPersons = new Set();
      for (const pair of pairs) {
        if (usedPlayers.has(pair.playerId) || usedPersons.has(pair.personIdx)) continue;
        usedPlayers.add(pair.playerId);
        usedPersons.add(pair.personIdx);
        matched.set(pair.playerId, persons[pair.personIdx]);
      }
      return matched;
    }

    /**
     * Punch a real human silhouette cutout onto the AR offscreen canvas using destination-out.
     */
    static drawOcclusionMask(arCtx, rect, person) {
      if (!person || !person.maskCanvas) return;
      const [sx, sy, sw, sh] = person.maskSrcRect;
      arCtx.save();
      arCtx.globalCompositeOperation = "destination-out";
      arCtx.globalAlpha = 1.0;
      arCtx.imageSmoothingEnabled = true;
      arCtx.imageSmoothingQuality = "high";
      arCtx.drawImage(
        person.maskCanvas,
        sx, sy, sw, sh,
        rect.x, rect.y, rect.w, rect.h
      );
      arCtx.restore();
    }

    /**
     * Draw live YOLO-Seg person outline, crown dot, and foot dot during calibration/preview.
     */
    static drawDebugOverlay(ctx, rect, persons, highlightBest = false) {
      if (!persons || !persons.length) return;
      ctx.save();
      for (let i = 0; i < persons.length; i++) {
        const p = persons[i];
        const isPrimary = i === 0;
        const [u1, v1, u2, v2] = p.bboxNorm;
        const x = rect.x + u1 * rect.w;
        const y = rect.y + v1 * rect.h;
        const w = (u2 - u1) * rect.w;
        const h = (v2 - v1) * rect.h;

        // Subtle tinted silhouette overlay
        const [sx, sy, sw, sh] = p.maskSrcRect;
        ctx.save();
        ctx.globalAlpha = isPrimary && highlightBest ? 0.26 : 0.16;
        ctx.drawImage(p.maskCanvas, sx, sy, sw, sh, rect.x, rect.y, rect.w, rect.h);
        ctx.restore();

        // Bounding box
        ctx.strokeStyle = isPrimary ? "#00E8C6" : "#FF9F43";
        ctx.lineWidth = isPrimary ? 2.2 : 1.4;
        ctx.strokeRect(x, y, w, h);

        // Confidence label
        ctx.font = "700 11px ui-monospace, monospace";
        ctx.fillStyle = isPrimary ? "#00E8C6" : "#FF9F43";
        ctx.textAlign = "left";
        ctx.textBaseline = "bottom";
        ctx.fillText(`PERSON ${Math.round(p.conf * 100)}%`, x + 3, Math.max(rect.y + 14, y - 3));

        // Head-crown anchor (cyan)
        if (!p.crownClipped) {
          const cx = rect.x + p.crown[0] * rect.w;
          const cy = rect.y + p.crown[1] * rect.h;
          ctx.fillStyle = "#00E8C6";
          ctx.strokeStyle = "#10131A";
          ctx.lineWidth = 2.5;
          ctx.beginPath();
          ctx.arc(cx, cy, 5.5, 0, Math.PI * 2);
          ctx.fill();
          ctx.stroke();
        }
        // Foot-contact anchor (gold)
        if (!p.footClipped) {
          const fx = rect.x + p.foot[0] * rect.w;
          const fy = rect.y + p.foot[1] * rect.h;
          ctx.fillStyle = "#DFFF00";
          ctx.strokeStyle = "#10131A";
          ctx.lineWidth = 2.5;
          ctx.beginPath();
          ctx.arc(fx, fy, 5.5, 0, Math.PI * 2);
          ctx.fill();
          ctx.stroke();
        }
      }
      ctx.restore();
    }
  }

  global.YoloSegCameraEngine = YoloSegCameraEngine;
})(window);
