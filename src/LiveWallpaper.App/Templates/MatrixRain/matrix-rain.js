"use strict";

const SHADES = 14;

let p = {};
let glyphs = [];
let sheet = null;     // every character in every shade, drawn in advance: much faster than drawing text
let cell = 1;         // height of one character in real pixels
let cellWidth = 1;
let rows = 0;
let columns = [];

vibepaper.start({
  update(props, changed) {
    p = props;
    if (changed.size > 1 || !(changed.has("speed") || changed.has("fpsLimit"))) prepare();
  },
  resize: prepare,

  draw(ctx, dt) {
    ctx.setTransform(1, 0, 0, 1, 0, 0); // whole pixels, or thin lines would show between the characters
    for (let i = 0; i < columns.length; i++) {
      const column = columns[i];
      column.head += p.speed * 2.5 * column.pace * dt;
      const head = Math.floor(column.head);
      if (head === column.drawn) continue; // nothing moved here: the picture of last time is still right

      for (let row = Math.max(0, column.drawn + 1); row <= head && row < rows; row++)
        column.chars[row] = Math.floor(Math.random() * glyphs.length);
      if (Math.random() < 0.3) column.chars[Math.floor(Math.random() * rows)] = Math.floor(Math.random() * glyphs.length);
      drawColumn(ctx, i, column, column.drawn, head);
      column.drawn = head;

      if (head - p.fade > rows) {
        column.head = -Math.random() * rows * 0.6;
        column.drawn = Math.floor(column.head);
        column.pace = newPace();
      }
    }
  },
});

const newPace = () => 0.5 + Math.random();

function drawColumn(ctx, index, column, before, head) {
  // From the last character that has to be wiped out, down to the bright one in front.
  for (let row = Math.max(0, before - p.fade); row <= head && row < rows; row++) {
    const age = head - row;
    const shade = age === 0 ? SHADES : Math.max(0, Math.ceil((1 - age / p.fade) * (SHADES - 1)));
    ctx.drawImage(sheet, column.chars[row] * cellWidth, shade * cell, cellWidth, cell, index * cellWidth, row * cell, cellWidth, cell);
  }
}

function prepare() {
  const { canvas, ctx, scale } = vibepaper;
  cell = Math.max(2, Math.round(p.fontSize * scale));
  glyphs = characters();
  ctx.font = font();
  cellWidth = Math.max(2, Math.ceil(Math.max(...glyphs.map(g => ctx.measureText(g).width)) * 1.12));
  sheet = drawSheet();
  rows = Math.ceil(canvas.height / cell);

  ctx.setTransform(1, 0, 0, 1, 0, 0);
  ctx.fillStyle = p.background;
  ctx.fillRect(0, 0, canvas.width, canvas.height);

  // Start in the middle of the rain, not with an empty screen.
  columns = Array.from({ length: Math.ceil(canvas.width / cellWidth) }, (_, index) => {
    const head = Math.random() * (rows + p.fade) * 1.4 - rows * 0.4;
    const column = {
      head, drawn: Math.floor(head), pace: newPace(),
      chars: Array.from({ length: rows }, () => Math.floor(Math.random() * glyphs.length)),
    };
    drawColumn(ctx, index, column, column.drawn, column.drawn);
    return column;
  });
}

function characters() {
  const range = (from, to) => Array.from({ length: to - from + 1 }, (_, i) => String.fromCharCode(from + i));
  switch (p.charset) {
    case "letters": return [...range(48, 57), ...range(65, 90)];
    case "binary": return ["0", "1"];
    case "custom": {
      const own = [...new Set([...p.customChars].filter(c => c.trim()))].slice(0, 80);
      return own.length > 0 ? own : ["?"];
    }
    default: return [...range(0xff71, 0xff9d), ...range(48, 57)]; // half-width katakana, as in the film
  }
}

const font = () => `600 ${cell * 0.88}px Consolas, "MS Gothic", "Yu Gothic", monospace`;

/** One row per shade. Row 0 is just background, the last row is the bright front character. */
function drawSheet() {
  const canvas = document.createElement("canvas");
  canvas.width = glyphs.length * cellWidth;
  canvas.height = (SHADES + 1) * cell;
  const ctx = canvas.getContext("2d", { alpha: false });
  ctx.fillStyle = p.background;
  ctx.fillRect(0, 0, canvas.width, canvas.height);
  ctx.font = font();
  ctx.textAlign = "center";
  ctx.textBaseline = "middle";
  for (let shade = 1; shade <= SHADES; shade++) {
    const front = shade === SHADES;
    glyphs.forEach((glyph, i) => {
      const x = (i + 0.5) * cellWidth, y = (shade + 0.53) * cell;
      ctx.save();
      ctx.beginPath();
      ctx.rect(i * cellWidth, shade * cell, cellWidth, cell); // nothing may spill into the next character
      ctx.clip();
      ctx.globalAlpha = front ? 1 : (shade / (SHADES - 1)) ** 1.4;
      ctx.fillStyle = p.color;
      ctx.fillText(glyph, x, y);
      if (front) {
        ctx.globalAlpha = 0.75;
        ctx.fillStyle = "#ffffff";
        ctx.fillText(glyph, x, y);
      }
      ctx.restore();
    });
  }
  return canvas;
}
