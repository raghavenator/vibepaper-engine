"use strict";

const SPRITE = 512;

let p = {};
let bubbles = [];
let sprites = []; // one blurred bubble per color, drawn in advance. Blurring every frame would be very slow.

// Sizes are kept as 0 to 1 between the smallest and the largest, so they can change while it runs.
const newBubble = () => ({
  x: Math.random(), y: Math.random(), size: Math.random(), color: Math.floor(Math.random() * 4),
  pace: 0.5 + Math.random(), sway: Math.random() * Math.PI * 2, strength: 0.5 + Math.random() * 0.5,
});

vibepaper.start({
  update(props, changed) {
    p = props;
    while (bubbles.length < p.count) bubbles.push(newBubble());
    bubbles.length = p.count;
    if (["color1", "color2", "color3", "color4", "blur"].some(id => changed.has(id)))
      sprites = [p.color1, p.color2, p.color3, p.color4].map(drawSprite);
  },

  draw(ctx, dt) {
    const { width, height } = vibepaper;
    ctx.fillStyle = p.background;
    ctx.fillRect(0, 0, width, height);
    ctx.globalCompositeOperation = p.glow ? "lighter" : "source-over";

    const small = Math.min(p.minSize, p.maxSize), large = Math.max(p.minSize, p.maxSize);
    for (const b of bubbles) {
      const size = small + (large - small) * b.size;
      const room = height + size; // from just below the screen to just above it
      b.y -= p.speed * 14 * b.pace * dt / room;
      if (b.y < 0) {
        b.y += 1;
        b.x = Math.random();
      }
      b.sway += p.speed * 0.1 * b.pace * dt;
      const x = b.x * width + Math.sin(b.sway) * 40 - size / 2;
      ctx.globalAlpha = p.opacity / 100 * b.strength;
      ctx.drawImage(sprites[b.color], x, b.y * room - size, size, size);
    }
    ctx.globalAlpha = 1;
    ctx.globalCompositeOperation = "source-over";
  },
});

function drawSprite(color) {
  const canvas = document.createElement("canvas");
  canvas.width = canvas.height = SPRITE;
  const ctx = canvas.getContext("2d");
  const r = SPRITE / 2;
  const at = alpha => color + Math.round(alpha * 255).toString(16).padStart(2, "0");

  // A disc with a slightly brighter rim, as a camera lens makes it. More blur eats into it from the outside.
  const solid = 0.985 * (1 - p.blur / 100);
  const gradient = ctx.createRadialGradient(r, r, 0, r, r, r);
  const middle = 0.7 + 0.3 * Math.min(1, p.blur / 30); // the rim disappears as soon as there is some blur
  gradient.addColorStop(0, at(middle));
  gradient.addColorStop(solid * 0.85, at(middle));
  gradient.addColorStop(solid, at(1));
  for (const t of [0.25, 0.5, 0.75]) // an S-curve: a straight fade would show an edge
    gradient.addColorStop(solid + (1 - solid) * t, at(1 - t * t * (3 - 2 * t)));
  gradient.addColorStop(1, at(0));
  ctx.fillStyle = gradient;
  ctx.fillRect(0, 0, SPRITE, SPRITE);
  return canvas;
}
