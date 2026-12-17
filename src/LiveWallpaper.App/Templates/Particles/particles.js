"use strict";

const LINK_SHADES = 6;      // lines fade with distance, in this many steps
const MOUSE_REACH = 260;

// Positions are stored as 0..1 of the screen, and sizes and colors as a random "draw of the lot" from 0 to 1.
// That way every setting can change while it runs without starting over.
let particles = [];
let p = {};

function newParticle() {
  const angle = Math.random() * Math.PI * 2;
  return {
    x: Math.random(), y: Math.random(),
    dx: Math.cos(angle), dy: Math.sin(angle),
    pace: 0.4 + Math.random() * 0.9,
    size: Math.random(), color: Math.random(),
    pushX: 0, pushY: 0,
    sx: 0, sy: 0, // place on screen, worked out every frame
  };
}

vibepaper.start({
  update(props) {
    p = props;
    while (particles.length < p.count) particles.push(newParticle());
    particles.length = Math.max(0, Math.round(p.count));
  },

  draw(ctx, dt) {
    const { width, height } = vibepaper;
    ctx.fillStyle = p.background;
    ctx.fillRect(0, 0, width, height);

    move(dt, width, height);
    if (p.links) drawLinks(ctx);
    drawDots(ctx);
  },
});

function move(dt, width, height) {
  const distance = p.speed * 12 * dt;
  const margin = Math.max(p.minSize, p.maxSize);
  const mouse = p.mouse === "none" ? null : vibepaper.mouse;
  const direction = p.mouse === "pull" ? -1 : 1;

  for (const a of particles) {
    let x = a.x * width + (a.dx * a.pace * distance) + a.pushX * dt;
    let y = a.y * height + (a.dy * a.pace * distance) + a.pushY * dt;

    if (mouse) {
      const mx = x - mouse.x, my = y - mouse.y;
      const d = Math.hypot(mx, my);
      if (d > 1 && d < MOUSE_REACH) {
        const force = (1 - d / MOUSE_REACH) * 1400 * direction * dt;
        a.pushX += mx / d * force;
        a.pushY += my / d * force;
      }
    }
    const drag = Math.exp(-2.5 * dt);
    a.pushX *= drag;
    a.pushY *= drag;

    // Leave on one side, come back on the other.
    if (x < -margin) x = width + margin; else if (x > width + margin) x = -margin;
    if (y < -margin) y = height + margin; else if (y > height + margin) y = -margin;
    a.x = x / width; a.y = y / height;
    a.sx = x; a.sy = y;
  }
}

function drawDots(ctx) {
  const small = Math.min(p.minSize, p.maxSize), large = Math.max(p.minSize, p.maxSize);
  [p.color1, p.color2, p.color3].forEach((color, index) => {
    ctx.fillStyle = color;
    ctx.beginPath();
    for (const a of particles) {
      if (Math.min(2, Math.floor(a.color * 3)) !== index) continue;
      const radius = small + (large - small) * a.size;
      ctx.moveTo(a.sx + radius, a.sy);
      ctx.arc(a.sx, a.sy, radius, 0, Math.PI * 2);
    }
    ctx.fill();
  });
}

function drawLinks(ctx) {
  // Sort the particles into squares as large as the line reach. Then each one only has to be compared with
  // those in its own and neighbouring squares, instead of with all others.
  const reach = p.linkDistance;
  const squares = new Map();
  const key = (column, row) => column * 10007 + row;
  for (const a of particles) {
    a.column = Math.floor(a.sx / reach);
    a.row = Math.floor(a.sy / reach);
    const k = key(a.column, a.row);
    if (squares.has(k)) squares.get(k).push(a); else squares.set(k, [a]);
  }

  const shades = Array.from({ length: LINK_SHADES }, () => []);
  const connect = (a, b) => {
    const dx = a.sx - b.sx, dy = a.sy - b.sy;
    const d2 = dx * dx + dy * dy;
    if (d2 >= reach * reach) return;
    const closeness = 1 - Math.sqrt(d2) / reach;
    shades[Math.min(LINK_SHADES - 1, Math.floor(closeness * LINK_SHADES))].push(a, b);
  };
  for (const group of squares.values()) {
    for (let i = 0; i < group.length; i++) {
      for (let j = i + 1; j < group.length; j++) connect(group[i], group[j]);
    }
    // Half of the neighbours: the other half finds this square by itself.
    for (const [c, r] of [[1, 0], [-1, 1], [0, 1], [1, 1]]) {
      const other = squares.get(key(group[0].column + c, group[0].row + r));
      if (other) for (const a of group) for (const b of other) connect(a, b);
    }
  }

  ctx.strokeStyle = p.color2;
  ctx.lineWidth = 1.8;
  shades.forEach((pairs, shade) => {
    if (pairs.length === 0) return;
    ctx.globalAlpha = (shade + 0.5) / LINK_SHADES * 0.85;
    ctx.beginPath();
    for (let i = 0; i < pairs.length; i += 2) {
      ctx.moveTo(pairs[i].sx, pairs[i].sy);
      ctx.lineTo(pairs[i + 1].sx, pairs[i + 1].sy);
    }
    ctx.stroke();
  });
  ctx.globalAlpha = 1;
}
