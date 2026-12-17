"use strict";

// One block is described once, and the graphics card draws it thousands of times, each at its own place in a grid.
// The height and color of every block are worked out on the graphics card too, so the page itself has little to do.

const VIEW = 0.3164;      // how wide the camera looks across the shorter side of the monitor (tangent of half the angle)
const MAX_BLOCKS = 60000;
const CAMERA = ["blockSize", "waveHeight", "tilt", "turn", "distance"]; // these change which blocks are in view

let p = {};
let phase = 0;
let camera = null;

const blocks = createBlocks();

vibepaper.start({
  update(props, changed) {
    p = props;
    if (vibepaper.width > 1 && CAMERA.some(id => changed.has(id))) placeCamera();
  },
  resize() {
    blocks.resize(vibepaper.canvas.width, vibepaper.canvas.height);
    placeCamera();
  },
  draw(ctx, dt) {
    phase = (phase + p.speed * 0.262 * dt) % (Math.PI * 2); // all waves are back at the start after one round
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    if (blocks.draw()) {
      ctx.drawImage(blocks.canvas, 0, 0);
    } else {
      ctx.fillStyle = p.background;
      ctx.fillRect(0, 0, vibepaper.canvas.width, vibepaper.canvas.height);
    }
  },
});

/** Works out where the camera is and which blocks it can see. */
function placeCamera() {
  const { width, height } = vibepaper;
  const unit = Math.min(width, height);
  const tilt = p.tilt * Math.PI / 180, turn = p.turn * Math.PI / 180;
  const step = p.blockSize * 0.1, tallest = p.waveHeight * 0.32;

  const flat = [Math.sin(turn), Math.cos(turn)]; // the direction it looks in, seen from above
  const forward = [flat[0] * Math.cos(tilt), flat[1] * Math.cos(tilt), -Math.sin(tilt)];
  const right = [flat[1], -flat[0], 0];
  const up = [flat[0] * Math.sin(tilt), flat[1] * Math.sin(tilt), Math.cos(tilt)];
  // It circles around a point in the middle, but never dives into the waves.
  const distance = Math.max(p.distance, (tallest + 1.5) / Math.sin(tilt));
  const position = [0, -1.9, 0].map((c, i) => c - forward[i] * distance);

  const view = [VIEW * width / unit, VIEW * height / unit];
  let far = distance * 3.2;
  let places = [];
  for (;;) {
    places = findBlocks(position, forward, right, up, view, far, step, tallest);
    if (places.length / 2 <= MAX_BLOCKS) break;
    far *= 0.85; // too many small ones: let them fade out sooner
  }
  camera = { position, forward, right, up, view, far, step };
  blocks.place(new Float32Array(places));
}

function findBlocks(position, forward, right, up, view, far, step, tallest) {
  const places = [];
  const margin = tallest + step * 2;
  const reach = Math.ceil(far / step);
  const middle = [Math.round(position[0] / step), Math.round(position[1] / step)];
  const dot = (a, x, y, z) => a[0] * x + a[1] * y + a[2] * z;
  for (let row = -reach; row <= reach; row++) {
    for (let column = -reach; column <= reach; column++) {
      const x = (middle[0] + column) * step, y = (middle[1] + row) * step;
      const dx = x - position[0], dy = y - position[1], dz = -position[2];
      const depth = dot(forward, dx, dy, dz);
      if (depth < -margin || depth > far) continue;
      if (Math.abs(dot(right, dx, dy, dz)) > depth * view[0] + margin * 1.5) continue;
      if (Math.abs(dot(up, dx, dy, dz)) > depth * view[1] + margin * 1.5) continue;
      places.push(x, y);
    }
    if (places.length / 2 > MAX_BLOCKS) break;
  }
  return places;
}

function createBlocks() {
  const vertexCode = `#version 300 es
    precision highp float;
    layout(location = 0) in vec3 corner; // x and y from -1 to 1, z is 0 at the top and -1 at the bottom
    layout(location = 1) in vec3 face;   // the direction this side faces
    layout(location = 2) in vec2 place;
    uniform vec3 position, forward, right, up;
    uniform vec2 view;
    uniform float far, size, gap, phase, waveHeight, waveLength;
    out vec3 world, normal;
    out vec2 local;
    out float level, above, depth;

    float wave(vec2 at) {
      at /= waveLength;
      return sin(at.x * 0.45 + phase) + sin(at.y * 0.38 - at.x * 0.2 + phase)
           + sin(length(at - vec2(3.0, -2.0)) * 0.7 - 2.0 * phase) * 0.9;
    }

    void main() {
      float height = wave(place);
      level = clamp((height * 0.55 + 1.4) / 2.8, 0.0, 1.0);
      world = vec3(place + corner.xy * size * 0.5 * (1.0 - gap), height * waveHeight + corner.z * (waveHeight * 2.0 + size));
      // How far this point sticks out above the next block on this side. Below that it is in the dark gap.
      above = (world.z - wave(place + face.xy * size) * waveHeight) / size;
      normal = face;
      local = corner.xy;

      vec3 seen = world - position;
      depth = dot(seen, forward);
      const float near = 0.2;
      gl_Position = vec4(dot(seen, right) / view.x, dot(seen, up) / view.y,
                         (depth * (far * 1.2 + near) - 2.0 * far * 1.2 * near) / (far * 1.2 - near), depth);
    }`;

  const fragmentCode = `#version 300 es
    precision highp float;
    uniform vec3 position, right, forward, colorLow, colorMid, colorHigh, light1, light2, background;
    uniform float far, shine;
    in vec3 world, normal;
    in vec2 local;
    in float level, above, depth;
    out vec4 result;

    // Light from a large lamp: part of it spreads evenly, part is a soft reflection of the lamp itself.
    vec3 lit(vec3 color, vec3 n, vec3 toEye, vec3 lamp, vec3 light) {
      vec3 toLamp = normalize(lamp - world);
      float spread = max(dot(n, toLamp), 0.0);
      float mirror = pow(max(dot(n, normalize(toLamp + toEye)), 0.0), mix(12.0, 70.0, shine));
      return light * (color * spread * 0.75 + mix(vec3(0.35), color, 0.35) * mirror * spread * shine * 2.4);
    }

    void main() {
      vec3 color = level < 0.5 ? mix(colorLow, colorMid, level * 2.0) : mix(colorMid, colorHigh, level * 2.0 - 1.0);
      vec3 n = normal;
      float open = 1.0;
      if (n.z > 0.5) {
        // Rounded edges: lean the surface outwards close to the edge. Left out where that gets too small to see.
        vec2 fine = fwidth(local);
        vec2 edge = smoothstep(vec2(0.86), vec2(1.0), abs(local)) * sign(local) * clamp(1.4 - fine * 7.0, 0.0, 1.0);
        n = normalize(vec3(edge * 0.9, 1.0));
      } else {
        open = 0.12 + 0.88 * smoothstep(-0.15, 0.9, above);
      }

      vec3 toEye = normalize(position - world);
      // The lamps move along with the camera, so every direction is lit equally well.
      vec3 ahead = normalize(vec3(forward.xy + vec2(0.0, 1e-5), 0.0));
      vec3 c = color * 0.30 + color * background * 0.6;
      c += lit(color, n, toEye, right * 8.0 - ahead * 4.0 + vec3(0.0, 0.0, 12.0), light1);
      c += lit(color, n, toEye, -right * 10.0 + ahead * 6.0 + vec3(0.0, 0.0, 10.0), light2);
      float glance = pow(1.0 - max(dot(n, toEye), 0.0), 4.0);
      c += (background + light2 * 0.15) * glance * shine;
      c = mix(background * 0.5 + color * 0.07, c, open);

      c = mix(c, background, smoothstep(far * 0.45, far * 0.97, depth));
      c = c * (1.0 + c * 0.12) / (1.0 + c * 0.45);       // keeps bright spots from turning into flat white
      result = vec4(pow(c, vec3(1.0 / 2.2)), 1.0);
    }`;

  const canvas = document.createElement("canvas");
  const gl = canvas.getContext("webgl2", { alpha: false, antialias: true });
  let uniforms = null, placeBuffer = null;
  let places = new Float32Array();

  // The graphics card can be reset, for example by a driver update. Then everything has to be set up again.
  canvas.addEventListener("webglcontextlost", event => { event.preventDefault(); uniforms = null; });
  canvas.addEventListener("webglcontextrestored", () => { setUp(); upload(); });
  if (gl) setUp();
  else console.error("WebGL is not available, so the blocks can't be shown.");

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

    // The top and four sides, two triangles each. Nobody ever sees the bottom.
    const data = [];
    const addFace = (normal, corners) => { for (const i of [0, 1, 2, 0, 2, 3]) data.push(...corners[i], ...normal); };
    addFace([0, 0, 1], [[-1, -1, 0], [1, -1, 0], [1, 1, 0], [-1, 1, 0]]);
    for (const [x, y] of [[0, -1], [1, 0], [0, 1], [-1, 0]]) {
      const a = [x + y, y - x], b = [x - y, y + x];
      addFace([x, y, 0], [[...a, -1], [...b, -1], [...b, 0], [...a, 0]]);
    }
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(data), gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 24, 0);
    gl.enableVertexAttribArray(1);
    gl.vertexAttribPointer(1, 3, gl.FLOAT, false, 24, 12);
    placeBuffer = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, placeBuffer);
    gl.enableVertexAttribArray(2);
    gl.vertexAttribPointer(2, 2, gl.FLOAT, false, 0, 0);
    gl.vertexAttribDivisor(2, 1); // one place per block
    gl.enable(gl.DEPTH_TEST);

    uniforms = {};
    for (let i = 0; i < gl.getProgramParameter(program, gl.ACTIVE_UNIFORMS); i++) {
      const { name } = gl.getActiveUniform(program, i);
      uniforms[name] = gl.getUniformLocation(program, name);
    }
  }

  function upload() {
    if (!uniforms) return;
    gl.bindBuffer(gl.ARRAY_BUFFER, placeBuffer);
    gl.bufferData(gl.ARRAY_BUFFER, places, gl.STATIC_DRAW);
  }

  return {
    canvas,
    resize(width, height) { canvas.width = width; canvas.height = height; },
    place(newPlaces) { places = newPlaces; upload(); },

    /** False when there is nothing to show. */
    draw() {
      if (!uniforms || !camera) return false;
      const background = toLight(p.background);
      const shown = background.map(c => Math.pow(c * (1 + c * 0.12) / (1 + c * 0.45), 1 / 2.2)); // as in the shader
      gl.viewport(0, 0, canvas.width, canvas.height);
      gl.clearColor(...shown, 1);
      gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);

      for (const id of ["position", "forward", "right", "up"]) gl.uniform3f(uniforms[id], ...camera[id]);
      for (const id of ["colorLow", "colorMid", "colorHigh", "light1", "light2"]) gl.uniform3f(uniforms[id], ...toLight(p[id]));
      gl.uniform3f(uniforms.background, ...background);
      gl.uniform2f(uniforms.view, ...camera.view);
      gl.uniform1f(uniforms.far, camera.far);
      gl.uniform1f(uniforms.size, camera.step);
      gl.uniform1f(uniforms.gap, p.gap / 100);
      gl.uniform1f(uniforms.phase, phase);
      gl.uniform1f(uniforms.waveHeight, p.waveHeight * 0.11);
      gl.uniform1f(uniforms.waveLength, p.waveLength / 5);
      gl.uniform1f(uniforms.shine, p.shine / 10);
      gl.drawArraysInstanced(gl.TRIANGLES, 0, 30, places.length / 2);
      return true;
    },
  };
}

/** A color like "#1c93b4" as amounts of light from 0 to 1. Screens don't show those evenly, hence the 2.2. */
function toLight(hex) {
  return [1, 3, 5].map(i => Math.pow(parseInt(hex.slice(i, i + 2), 16) / 255, 2.2));
}
