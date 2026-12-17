"use strict";

let p = {};
let phase = 0;
let waves = [];

vibepaper.start({
  update(props) { p = props; prepare(); },
  resize: prepare,

  draw(ctx, dt) {
    const { width, height } = vibepaper;
    phase += p.speed * 0.06 * dt; // added up, so that changing the speed doesn't make the waves jump

    // Turn the whole picture. Everything is drawn large enough to still reach into the corners.
    const reach = Math.hypot(width, height) / 2;
    ctx.translate(width / 2, height / 2);
    ctx.rotate(p.angle * Math.PI / 180);

    // The first layer is plain background, the others are waves on top of it.
    ctx.fillStyle = waves.background;
    ctx.fillRect(-reach, -reach, reach * 2, reach * 2);

    const step = reach / 45;
    for (const wave of waves) {
      ctx.fillStyle = wave.fill;
      ctx.beginPath();
      ctx.moveTo(-reach, reach);
      for (let x = -reach; x <= reach + step; x += step) {
        const u = x / 1000;
        const y = wave.top
          + Math.sin(u * wave.length1 + phase * wave.pace1 + wave.offset) * wave.height
          + Math.sin(u * wave.length2 - phase * wave.pace2 + wave.offset * 2) * wave.height * 0.45;
        ctx.lineTo(x, y);
      }
      ctx.lineTo(reach, reach);
      ctx.fill();
    }
  },
});

function prepare() {
  const { ctx, width, height } = vibepaper;
  const reach = Math.hypot(width, height) / 2;
  const colors = [p.color1, p.color2, p.color3, p.color4].slice(0, p.colorCount).map(parse);

  // How far the picture extends up and down after turning it: the waves are spread over that.
  const a = p.angle * Math.PI / 180;
  const extent = (Math.abs(width * Math.sin(a)) + Math.abs(height * Math.cos(a))) / 2;

  waves = [];
  for (let i = 0; i < p.waves; i++) {
    const t = (i + 1) / p.waves;
    const fill = ctx.createLinearGradient(-reach, 0, reach, 0);
    for (let stop = 0; stop <= 16; stop++) // a gentle swing between neighbouring colors
      fill.addColorStop(stop / 16, mix(colors, t - 0.12 + 0.14 * Math.sin(stop / 16 * 5 + i * 1.7), 0.85));
    waves.push({
      fill,
      top: -extent + extent * 2 * (i + 0.5) / (p.waves + 0.8),
      height: p.waveHeight * 14 * (0.7 + 0.6 * random(i)),
      length1: 1.6 + random(i + 20) * 1.8, length2: 3.5 + random(i + 40) * 3,
      pace1: 1.5 + random(i + 60) * 2, pace2: 1 + random(i + 80) * 2,
      offset: random(i + 100) * 10,
    });
  }
  waves.background = ctx.createLinearGradient(-reach, 0, reach, 0);
  waves.background.addColorStop(0, mix(colors, 0, 1));
  waves.background.addColorStop(1, mix(colors, 0.25, 1));
}

/** A fixed "random" number from 0 to 1 per index, so waves keep their shape when a setting changes. */
function random(index) {
  const x = Math.sin(index * 127.1 + 311.7) * 43758.5453;
  return x - Math.floor(x);
}

const parse = hex => [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16));

/** The color at t (0 to 1) when all colors are laid out in a row. */
function mix(colors, t, alpha) {
  const place = Math.min(1, Math.max(0, t)) * (colors.length - 1);
  const i = Math.min(colors.length - 2, Math.floor(place));
  const [r, g, b] = colors[i].map((c, n) => Math.round(c + (colors[i + 1][n] - c) * (place - i)));
  return `rgba(${r},${g},${b},${alpha})`;
}
