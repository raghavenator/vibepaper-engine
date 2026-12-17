"use strict";

// The picture is built from back to front: sky and stars (painted once), the aurora (drawn by the graphics card,
// every frame), the landscape (painted once), and the reflection in the water.

let p = {};
let phase = 0;
let horizon = 0;      // where the sky ends, in pixels from the top
let twinkling = [];   // the brighter stars

const sky = document.createElement("canvas");
const land = document.createElement("canvas");
const glow = document.createElement("canvas");  // a tiny, blurred copy of the aurora: the light around it
const light = document.createElement("canvas"); // the aurora and its glow together, for the reflection
const mirror = document.createElement("canvas"); // the small reflection, see reflect
const glowCtx = glow.getContext("2d");
const mirrorCtx = mirror.getContext("2d", { alpha: false });
const lightCtx = light.getContext("2d", { alpha: false });

const PAINTED = ["skyTop", "skyBottom", "stars", "land", "landColor", "lake", "horizon", "scene"];
const PHASE_LENGTH = 25600; // the movement repeats exactly after this, see the shader

const aurora = createAurora();

vibepaper.start({
  update(props, changed) {
    p = props;
    if (vibepaper.width > 1 && PAINTED.some(id => changed.has(id))) paint();
  },
  resize: paint,

  draw(ctx, dt, time) {
    const { width, height } = vibepaper;
    phase = (phase + p.speed * 0.1 * dt) % PHASE_LENGTH; // added up, so that changing the speed doesn't make it jump

    ctx.globalCompositeOperation = "source-over";
    ctx.globalAlpha = 1;
    ctx.drawImage(sky, 0, 0, width, height);

    ctx.fillStyle = "#fff";
    for (const star of twinkling) {
      ctx.globalAlpha = star.alpha * (0.55 + 0.45 * Math.sin(time * star.pace + star.offset));
      ctx.beginPath();
      ctx.arc(star.x, star.y, star.size, 0, 7);
      ctx.fill();
    }
    ctx.globalAlpha = 1;

    if (aurora.draw(horizon)) {
      glowCtx.filter = "blur(4px)";
      glowCtx.globalCompositeOperation = "copy";
      glowCtx.drawImage(aurora.canvas, 0, 0, glow.width, glow.height);
      lightCtx.globalCompositeOperation = "copy";
      lightCtx.drawImage(aurora.canvas, 0, 0, light.width, light.height);
      lightCtx.globalCompositeOperation = "screen";
      lightCtx.globalAlpha = 0.5;
      lightCtx.drawImage(glow, 0, 0, light.width, light.height);
      lightCtx.globalAlpha = 1;

      ctx.globalCompositeOperation = "screen"; // light on light gets brighter, but never harsh
      ctx.drawImage(light, 0, 0, width, horizon);
      if (p.lake) reflect(ctx, time);
      ctx.globalCompositeOperation = "source-over";
    }
    ctx.drawImage(land, 0, 0, width, height);
  },
});

/** The aurora upside down in the water, row by row, so that it can sway from side to side like on small waves. */
function reflect(ctx, time) {
  const { width, height } = vibepaper;
  const rows = mirror.height, edge = 8;
  mirrorCtx.globalCompositeOperation = "copy";
  mirrorCtx.drawImage(light, 0, 0, 1, 1, 0, 0, 1, 1); // clears it
  mirrorCtx.globalCompositeOperation = "source-over";
  for (let row = 0; row < rows; row++) {
    const near = row / rows; // 0 at the far shore, 1 at the viewer
    const waves = Math.log(0.06 + near) * 26; // waves look larger when they are closer
    const sway = (Math.sin(waves - time * 1.1) + 0.6 * Math.sin(waves * 2.3 + time * 0.8)) * (0.3 + near * 2.2);
    // The water is lower than the sky is high, so the reflection is squeezed a little.
    const source = light.height * (1 - (row + 1) / rows * 0.9);
    mirrorCtx.drawImage(light, 0, source, light.width, light.height * 0.9 / rows,
      sway - edge, row, mirror.width + edge * 2, 1);
  }
  ctx.globalAlpha = 0.6;
  ctx.drawImage(mirror, 0, horizon, width, height - horizon); // enlarging the small picture softens it
  ctx.globalAlpha = 1;
}

// ---- Sky and landscape ----

/** Paints everything that stands still. */
function paint() {
  const { width, height, scale, canvas } = vibepaper;
  const hasGround = p.land !== "none" || p.lake;
  horizon = hasGround ? Math.round(height * (1 - p.horizon / 100)) : height;
  const unit = Math.min(width, height); // keeps mountains and trees in proportion on upright monitors
  const random = randomizer(p.scene);

  for (const layer of [sky, land]) {
    layer.width = canvas.width; // also clears it
    layer.height = canvas.height;
  }
  glow.width = 96;
  glow.height = Math.max(8, Math.round(96 * horizon / width));
  light.width = Math.min(1280, canvas.width);
  light.height = Math.max(1, Math.round(light.width * horizon / width));
  mirror.width = Math.min(400, canvas.width);
  mirror.height = Math.max(1, Math.min(160, Math.round(mirror.width * (height - horizon) / width)));
  aurora.resize(light.width, light.height);

  const s = sky.getContext("2d");
  s.scale(scale, scale);
  const fill = s.createLinearGradient(0, 0, 0, horizon);
  fill.addColorStop(0, p.skyTop);
  fill.addColorStop(1, p.skyBottom);
  s.fillStyle = fill;
  s.fillRect(0, 0, width, height);

  twinkling = [];
  s.fillStyle = "#fff";
  for (let i = 0; i < p.stars; i++) {
    const x = random() * width, y = random() * horizon;
    const bright = random() ** 4;
    const size = 0.6 + bright * 1.3;
    const fade = Math.min(1, (horizon - y) / horizon * 3); // the air hides stars near the horizon
    const alpha = (0.25 + 0.75 * bright) * (0.2 + 0.8 * fade);
    if (bright > 0.35 && twinkling.length < 150) {
      twinkling.push({ x, y, size, alpha, pace: 0.6 + random() * 2, offset: random() * 7 });
    } else {
      s.globalAlpha = alpha;
      s.beginPath();
      s.arc(x, y, size, 0, 7);
      s.fill();
    }
  }
  s.globalAlpha = 1;

  if (p.lake) {
    const water = s.createLinearGradient(0, horizon, 0, height);
    water.addColorStop(0, mix(p.skyBottom, p.landColor, 0.35));
    water.addColorStop(1, mix(p.skyTop, p.landColor, 0.5));
    s.fillStyle = water;
    s.fillRect(0, horizon, width, height - horizon);
  }

  if (!hasGround) return;
  const l = land.getContext("2d");
  l.scale(scale, scale);
  paintLand(l, width, height, unit, random);

  if (p.lake) {
    // Mirror the land into the water, squeezed a little and see-through.
    l.save();
    l.beginPath();
    l.rect(0, horizon, width, height - horizon);
    l.clip();
    l.globalAlpha = 0.75;
    l.filter = `blur(${Math.max(0.5, 1.5 * scale)}px)`;
    l.translate(0, horizon);
    l.scale(1, -0.85);
    l.drawImage(land, 0, 0, canvas.width, horizon * scale, 0, -horizon, width, horizon);
    l.restore();
    // A thin bright line where the water begins.
    l.fillStyle = mix(p.skyBottom, "#ffffff", 0.25);
    l.globalAlpha = 0.35;
    l.fillRect(0, horizon - 0.5, width, 1.5);
    l.globalAlpha = 1;
  }
}

function paintLand(l, width, height, unit, random) {
  const bottom = p.lake ? horizon : height;
  const far = mix(p.landColor, p.skyBottom, 0.6);

  if (p.land === "mountains" || p.land === "both") {
    for (let layer = 0; layer < 3; layer++) {
      const tall = unit * [0.36, 0.23, 0.12][layer];
      const base = horizon + (p.lake ? 0 : unit * 0.02 * layer);
      const ridge = ridgeLine(random, width, tall, unit * [0.5, 0.36, 0.26][layer]);
      const color = mix(far, p.landColor, layer / 2);
      const fill = l.createLinearGradient(0, base - tall, 0, base);
      fill.addColorStop(0, color);
      fill.addColorStop(1, mix(color, p.skyBottom, 0.3 - layer * 0.12)); // mist in the valleys
      l.fillStyle = fill;
      l.beginPath();
      l.moveTo(0, bottom);
      for (let x = 0; x <= width + 3; x += 3) l.lineTo(x, base - ridge(x));
      l.lineTo(width, bottom);
      l.fill();
    }
  }

  if (p.land === "forest" || p.land === "both") {
    const rows = p.lake ? 2 : 4;
    for (let row = 0; row < rows; row++) {
      const near = (row + 1) / rows;
      const size = unit * (p.lake ? 0.035 + 0.03 * near : 0.035 + 0.1 * near);
      const base = p.lake ? horizon : horizon + (height - horizon) * (row / rows) * 0.9;
      const rise = ridgeLine(random, width, size * (p.lake ? 0.7 : 1.4), unit * 0.9);
      l.fillStyle = mix(mix(p.landColor, p.skyBottom, 0.35), p.landColor, near);
      l.beginPath();
      l.moveTo(0, bottom);
      for (let x = 0; x <= width + 8; x += 8) l.lineTo(x, base - rise(x));
      l.lineTo(width, bottom);
      l.fill();
      for (let x = -size; x < width + size; x += size * (0.16 + random() * 0.3))
        paintTree(l, x, base - rise(x) + size * 0.08, size * (0.55 + random() ** 2 * 0.75), random);
    }
  }
}

/** A conifer: a narrow stack of branches that get wider towards the ground. */
function paintTree(l, x, y, size, random) {
  const layers = 9, wide = size * (0.17 + random() * 0.07);
  l.beginPath();
  l.moveTo(x, y - size);
  for (const side of [1, -1]) {
    for (let n = 0; n < layers; n++) {
      const i = side === 1 ? n : layers - 1 - n;
      const down = y - size + size * (i + 1) / layers;
      const reach = wide * ((i + 1) / layers) * (0.75 + random() * 0.4);
      const inner = [x + side * reach * 0.45, down - size * 0.02], outer = [x + side * reach, down + size * 0.02];
      if (side === 1) { l.lineTo(...outer); l.lineTo(...inner); }
      else { l.lineTo(...inner); l.lineTo(...outer); }
    }
  }
  l.fill();
}

/** A function that gives the height of a rugged ridge at x. */
function ridgeLine(random, width, tall, peakWidth) {
  const octaves = [];
  for (let o = 0, size = peakWidth, weight = 1; size > 4; o++, size /= 2.1, weight *= 0.46) {
    const points = Array.from({ length: Math.ceil(width / size) + 3 }, random);
    octaves.push({ size, weight, points });
  }
  const total = octaves.reduce((sum, o) => sum + o.weight, 0);
  return x => {
    let sum = 0;
    for (const { size, weight, points } of octaves) {
      const at = Math.max(0, x / size), i = Math.min(points.length - 2, Math.floor(at));
      sum += weight * (points[i] + (points[i + 1] - points[i]) * Math.min(1, at - i));
    }
    return tall * (0.08 + 0.92 * Math.max(0, sum / total * 1.5 - 0.3) ** 1.3); // wide valleys, steep tops
  };
}

/** A "random" generator that always gives the same row of numbers (0 to 1) for the same start. */
function randomizer(seed) {
  let state = seed * 7919;
  return () => {
    state = (state + 0x6d2b79f5) | 0;
    let t = Math.imul(state ^ (state >>> 15), 1 | state);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function parse(hex) { return [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16)); }

function mix(from, to, amount) {
  const a = parse(from), b = parse(to);
  return "#" + a.map((c, i) => Math.round(c + (b[i] - c) * amount).toString(16).padStart(2, "0")).join("");
}

// ---- The aurora ----

/**
 * Each ribbon is a long strip standing on a curved line, like a curtain seen from below. Where the line doubles
 * back the strip overlaps itself, which gives the bright folds. The graphics card does all of the work.
 */
function createAurora() {
  const SEGMENTS = 900;

  const vertexCode = `
    precision highp float;
    attribute vec2 point;      // x: 0 to 1 along the ribbon, y: 0 at the bottom, 1 at the top
    uniform float phase, ribbon, seed, folds, tall, place, span;
    uniform vec2 view;         // size of the sky, with 1 = the shorter side of the monitor
    varying float along, up, strength;
    const float TAU = 6.2831853;

    // Every pace below is a multiple of 0.01. So after a phase of 25600 all of it is back where it began.
    float wave(float x, float pace, float offset) { return sin(TAU * (x + phase * pace + offset)); }

    vec2 line(float s) {
      float o = seed + ribbon * 0.37;
      float amount = folds * (0.55 + 0.45 * wave(s * 0.23, 0.02, o * 1.3)); // more folds here, fewer there
      float x = s + amount * (0.085 * wave(s * 1.1, 0.05, o) + 0.034 * wave(s * 2.7, -0.07, o * 2.1)
                            + 0.012 * wave(s * 6.3, 0.11, o * 3.7));
      // The same waves a quarter turn later: the line moves in loops, towards and away from the viewer.
      float y = amount * (0.032 * wave(s * 1.1, 0.05, o + 0.25) + 0.014 * wave(s * 2.7, -0.07, o * 2.1 + 0.25)
                        + 0.005 * wave(s * 6.3, 0.11, o * 3.7 + 0.25));
      y += 0.05 * wave(s * 0.31, 0.03, o * 1.9) + 0.03 * wave(s * 0.67, -0.02, o * 0.7);
      return vec2(x, y);
    }

    void main() {
      float s = mix(-0.5, span + 0.5, point.x);
      vec2 here = line(s);
      float direction = (line(s + 0.002).x - here.x) / 0.002; // below 0 where the line doubles back
      float stretch = abs(direction);
      strength = 1.35 / (stretch + 0.35);           // seen from the side, more light is in the line of sight
      strength *= smoothstep(-0.3, 0.45, stretch);  // but less at the very turn, or it becomes a hard edge
      if (direction < 0.0) strength *= 0.8;
      along = s + ribbon * 17.0 + seed * 31.0;
      up = point.y;

      float height = tall * (0.8 + 0.2 * wave(s * 0.4, 0.04, ribbon * 0.61));
      vec2 position = vec2(here.x, place + here.y + up * height);
      position.x += (here.x - view.x * 0.5) * up * height * 0.35; // rays spread out towards the top
      gl_Position = vec4(position / view * 2.0 - 1.0, 0.0, 1.0);
    }`;

  const fragmentCode = `
    precision highp float;
    uniform vec3 color1, color2, color3;
    uniform float phase, rays, brightness, ribbon;
    varying float along, up, strength;

    float hash(float n) { return fract(sin(mod(n, 256.0) * 12.9898 + 4.1) * 43758.5453); }
    float noise(float x) {
      float i = floor(x), f = x - i;
      return mix(hash(i), hash(i + 1.0), f * f * (3.0 - 2.0 * f));
    }

    void main() {
      // Thin streaks that shimmer sideways, and large bright patches that wander along the ribbon.
      float fine = noise(along * 55.0 + phase * 0.6) * 0.6 + noise(along * 130.0 - phase * 0.9) * 0.4;
      float broad = noise(along * 14.0 - phase * 0.4);
      float streak = mix(1.0, (0.25 + 1.5 * fine * fine) * (0.45 + 0.95 * broad), rays);
      float patches = 0.3 + 1.0 * smoothstep(0.2, 0.85, noise(along * 2.2 + phase * 0.25));

      // Bright just above the lower edge, then fading out. Bright streaks reach higher.
      float reach = mix(1.0, 0.6 + 0.8 * broad, rays * 0.8);
      float body = smoothstep(0.0, 0.09, up) * exp(-up * 4.2 / reach) * smoothstep(1.0, 0.55, up);

      vec3 color = mix(color1, color2, smoothstep(0.08, 0.38, up));
      color = mix(color, color3, smoothstep(0.28, 0.72, up));
      vec3 result = color * body * streak * patches * strength * brightness;
      // A little grain hides the steps between the few dark shades a screen has.
      result += (fract(sin(dot(gl_FragCoord.xy, vec2(12.9898, 78.233)) + ribbon) * 43758.5453) - 0.5) / 255.0;
      gl_FragColor = vec4(clamp(result, 0.0, 1.0), 1.0);
    }`;

  const canvas = document.createElement("canvas");
  const gl = canvas.getContext("webgl", { alpha: false, depth: false, antialias: true });
  let places = null;

  // The graphics card can be reset, for example by a driver update. Then everything has to be set up again.
  canvas.addEventListener("webglcontextlost", event => { event.preventDefault(); places = null; });
  canvas.addEventListener("webglcontextrestored", setUp);
  if (gl) setUp();
  else console.error("WebGL is not available, so only the landscape is shown.");

  function setUp() {
    const program = gl.createProgram();
    for (const [type, code] of [[gl.VERTEX_SHADER, vertexCode], [gl.FRAGMENT_SHADER, fragmentCode]]) {
      const shader = gl.createShader(type);
      gl.shaderSource(shader, code);
      gl.compileShader(shader);
      if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) console.error(gl.getShaderInfoLog(shader));
      gl.attachShader(program, shader);
    }
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS)) return;
    gl.useProgram(program);

    const points = new Float32Array((SEGMENTS + 1) * 4);
    for (let i = 0; i <= SEGMENTS; i++) points.set([i / SEGMENTS, 0, i / SEGMENTS, 1], i * 4);
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
    gl.bufferData(gl.ARRAY_BUFFER, points, gl.STATIC_DRAW);
    const point = gl.getAttribLocation(program, "point");
    gl.enableVertexAttribArray(point);
    gl.vertexAttribPointer(point, 2, gl.FLOAT, false, 0, 0);
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_COLOR); // "screen": overlapping light never becomes a flat white

    places = {};
    for (const name of ["phase", "ribbon", "seed", "folds", "tall", "place", "span", "view",
      "color1", "color2", "color3", "rays", "brightness"]) places[name] = gl.getUniformLocation(program, name);
  }

  return {
    canvas,
    resize(width, height) { canvas.width = width; canvas.height = height; },

    /** False when there is nothing to show. */
    draw(skyHeight) {
      if (!places) return false;
      const unit = Math.min(vibepaper.width, vibepaper.height);
      const view = [vibepaper.width / unit, skyHeight / unit];
      gl.viewport(0, 0, canvas.width, canvas.height);
      gl.clearColor(0, 0, 0, 1);
      gl.clear(gl.COLOR_BUFFER_BIT);

      gl.uniform2f(places.view, ...view);
      gl.uniform1f(places.span, view[0]);
      gl.uniform1f(places.phase, phase);
      gl.uniform1f(places.seed, (p.scene * 0.618) % 1 * 5);
      gl.uniform1f(places.folds, p.folds / 5);
      gl.uniform1f(places.rays, p.rays / 10);
      for (const id of ["color1", "color2", "color3"])
        gl.uniform3f(places[id], ...parse(p[id]).map(c => c / 255));

      for (let i = 0; i < p.ribbons; i++) {
        // The first ribbon is the main one. The others are fainter, and spread out above and below it.
        const offset = i === 0 ? 0 : (i % 2 ? 1 : -1) * Math.ceil(i / 2) * 0.1;
        gl.uniform1f(places.ribbon, i);
        gl.uniform1f(places.place, view[1] * (0.18 + p.position * 0.065 + offset));
        gl.uniform1f(places.tall, (0.2 + p.rayHeight * 0.12) * (1 - i * 0.07));
        gl.uniform1f(places.brightness, p.brightness * 0.3 * (i === 0 ? 1 : 0.62));
        gl.drawArrays(gl.TRIANGLE_STRIP, 0, (SEGMENTS + 1) * 2);
      }
      return true;
    },
  };
}
