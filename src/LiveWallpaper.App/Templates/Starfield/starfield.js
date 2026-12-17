"use strict";

const SHADES = 8;     // far stars are dim and small, near ones bright and large, in this many steps
const NEAREST = 0.05; // depth runs from 1 (far away) to this (about to pass by)

let p = {};
let stars = [];

const newStar = depth => ({ x: Math.random() * 2 - 1, y: Math.random() * 2 - 1, depth });

vibepaper.start({
  update(props) {
    p = props;
    while (stars.length < p.count) stars.push(newStar(NEAREST + Math.random() * (1 - NEAREST)));
    stars.length = p.count;
  },

  draw(ctx, dt) {
    const { width, height } = vibepaper;
    ctx.fillStyle = p.background;
    ctx.fillRect(0, 0, width, height);
    ctx.strokeStyle = p.starColor;
    ctx.lineCap = "round"; // also turns a line without length into a dot

    const centerX = width / 2, centerY = height / 2;
    const reach = Math.max(width, height) / 2;
    const trail = p.trails * 0.012;
    const shades = Array.from({ length: SHADES }, () => []);

    for (const star of stars) {
      star.depth -= p.speed * 0.03 * dt;
      let x = centerX + star.x * reach / star.depth * 0.5;
      let y = centerY + star.y * reach / star.depth * 0.5;
      const gone = star.depth <= NEAREST || x < -50 || x > width + 50 || y < -50 || y > height + 50;
      if (gone && p.speed > 0) {
        Object.assign(star, newStar(1));
        continue;
      }
      const tail = star.depth + trail;
      const shade = Math.min(SHADES - 1, Math.floor((1 - star.depth) * SHADES));
      shades[Math.max(0, shade)].push(
        centerX + star.x * reach / tail * 0.5, centerY + star.y * reach / tail * 0.5, x, y);
    }

    shades.forEach((lines, shade) => {
      const nearness = (shade + 1) / SHADES;
      ctx.globalAlpha = 0.3 + 0.7 * nearness;
      ctx.lineWidth = p.size * (0.35 + 0.65 * nearness);
      ctx.beginPath();
      for (let i = 0; i < lines.length; i += 4) {
        ctx.moveTo(lines[i], lines[i + 1]);
        ctx.lineTo(lines[i + 2], lines[i + 3]);
      }
      ctx.stroke();
    });
    ctx.globalAlpha = 1;
  },
});
