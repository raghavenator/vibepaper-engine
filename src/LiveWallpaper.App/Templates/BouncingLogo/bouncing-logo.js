"use strict";

const CORNER = 14; // how close to the corner, in pixels, still counts as a hit

let p = {};
let logos = [];
let sparks = [];
let picture = null;      // the chosen image, once it has loaded
let sprites = [];        // the logo drawn in advance, once in every color
let spriteHeight = 1;

// x and y run from 0 to 1 over the room there is to move in, so a logo stays on screen when sizes change.
function newLogo(index) {
  const angle = (0.6 + Math.random() * 0.35) * (Math.random() < 0.5 ? 1 : -1);
  return {
    x: Math.random(), y: Math.random(),
    dx: Math.cos(angle) * (Math.random() < 0.5 ? 1 : -1), dy: Math.sin(angle),
    color: index % 5,
  };
}

vibepaper.start({
  update(props, changed) {
    p = props;
    while (logos.length < p.count) logos.push(newLogo(logos.length));
    logos.length = p.count;
    if (changed.has("image")) loadPicture(p.image);
    const look = ["text", "size", "changeColor", "color1", "color2", "color3", "color4", "color5"];
    if (look.some(id => changed.has(id))) drawSprites();
  },

  resize: drawSprites,

  draw(ctx, dt) {
    const { width, height } = vibepaper;
    ctx.fillStyle = p.background;
    ctx.fillRect(0, 0, width, height);
    for (const logo of logos) {
      move(logo, dt, width, height);
      ctx.drawImage(sprites[logo.color], logo.x * roomX(width), logo.y * roomY(height), p.size, spriteHeight);
    }
    drawSparks(ctx, dt);
  },
});

const roomX = width => Math.max(1, width - p.size);
const roomY = height => Math.max(1, height - spriteHeight);

function move(logo, dt, width, height) {
  const step = p.speed * 40 * dt;
  logo.x += logo.dx * step / roomX(width);
  logo.y += logo.dy * step / roomY(height);

  const hitX = logo.x <= 0 || logo.x >= 1, hitY = logo.y <= 0 || logo.y >= 1;
  if (!hitX && !hitY) return;
  logo.x = Math.min(1, Math.max(0, logo.x));
  logo.y = Math.min(1, Math.max(0, logo.y));
  if (hitX) logo.dx = Math.abs(logo.dx) * (logo.x <= 0 ? 1 : -1);
  if (hitY) logo.dy = Math.abs(logo.dy) * (logo.y <= 0 ? 1 : -1);
  if (p.changeColor) logo.color = (logo.color + 1) % 5;

  const fromSide = Math.min(logo.x, 1 - logo.x) * roomX(width);
  const fromTop = Math.min(logo.y, 1 - logo.y) * roomY(height);
  if (p.cornerEffect && fromSide < CORNER && fromTop < CORNER) celebrate(logo.x < 0.5 ? 0 : width, logo.y < 0.5 ? 0 : height);
}

function celebrate(x, y) {
  for (let i = 0; i < 140; i++) {
    const angle = Math.random() * Math.PI * 2, speed = 200 + Math.random() * 1100;
    sparks.push({ x, y, vx: Math.cos(angle) * speed, vy: Math.sin(angle) * speed, age: 0, life: 0.8 + Math.random() * 1.4, color: i % 5 + 1 });
  }
}

function drawSparks(ctx, dt) {
  for (const s of sparks) {
    s.age += dt;
    s.vy += 500 * dt;
    s.x += s.vx * dt;
    s.y += s.vy * dt;
    ctx.globalAlpha = Math.max(0, 1 - s.age / s.life);
    ctx.fillStyle = p["color" + s.color];
    ctx.fillRect(s.x - 5, s.y - 5, 10, 10);
  }
  ctx.globalAlpha = 1;
  sparks = sparks.filter(s => s.age < s.life);
}

function loadPicture(path) {
  picture = null;
  drawSprites();
  if (!path) return;
  const image = new Image();
  image.onload = () => {
    if (p.image !== path) return; // another one was chosen in the meantime
    picture = image;
    drawSprites();
  };
  image.src = path;
}

/** Prepares the logo in all colors, at exactly the size it is shown. */
function drawSprites() {
  const width = Math.max(1, Math.round(p.size * vibepaper.scale));
  const source = picture ? pictureCanvas(width) : textCanvas(width);
  spriteHeight = source.height / width * p.size;
  const tint = !picture || (p.changeColor && hasTransparency(source)); // a photo would become a plain block
  sprites = [1, 2, 3, 4, 5].map(n => {
    if (!tint) return source;
    const copy = newCanvas(source.width, source.height);
    const ctx = copy.getContext("2d");
    ctx.drawImage(source, 0, 0);
    ctx.globalCompositeOperation = "source-in"; // keeps the shape, replaces the color
    ctx.fillStyle = p["color" + n];
    ctx.fillRect(0, 0, copy.width, copy.height);
    return copy;
  });
}

function newCanvas(width, height) {
  const canvas = document.createElement("canvas");
  canvas.width = Math.max(1, Math.round(width));
  canvas.height = Math.max(1, Math.round(height));
  return canvas;
}

function pictureCanvas(width) {
  const ratio = picture.naturalHeight / picture.naturalWidth || 1;
  const canvas = newCanvas(width, width * ratio);
  canvas.getContext("2d").drawImage(picture, 0, 0, canvas.width, canvas.height);
  return canvas;
}

function textCanvas(width) {
  const text = p.text.trim() || " ";
  const font = size => `900 ${size}px "Segoe UI", sans-serif`;
  const measure = newCanvas(1, 1).getContext("2d");
  measure.font = font(100);
  const m = measure.measureText(text);
  const left = m.actualBoundingBoxLeft, wide = Math.max(1, left + m.actualBoundingBoxRight);
  const up = m.actualBoundingBoxAscent, high = Math.max(1, up + m.actualBoundingBoxDescent);

  const size = Math.min(100 * width / wide, 100 * width / high); // a single narrow letter shouldn't become a tower
  const canvas = newCanvas(width, high * size / 100);
  const ctx = canvas.getContext("2d");
  ctx.font = font(size);
  ctx.fillText(text, (width - wide * size / 100) / 2 + left * size / 100, up * size / 100);
  return canvas;
}

function hasTransparency(canvas) {
  const small = newCanvas(32, 32);
  const ctx = small.getContext("2d");
  ctx.drawImage(canvas, 0, 0, 32, 32);
  const pixels = ctx.getImageData(0, 0, 32, 32).data;
  let seeThrough = 0;
  for (let i = 3; i < pixels.length; i += 4) if (pixels[i] < 128) seeThrough++;
  return seeThrough > 20;
}
