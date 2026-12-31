// Makes a 1080×1920 "story" image of an event (the size WhatsApp Status, Instagram and TikTok
// stories use) and opens the phone's share sheet with it. Where a browser can't share files
// (most desktops), the image downloads instead and the link is copied.
window.bashShareCard = (() => {
  const W = 1080, H = 1920;
  const INK = "#15172B", DANFO = "#FFC529", PAPER = "#F2F3F7", JADE = "#0E9F6E";

  async function loadImage(url) {
    if (!url) return null;
    try {
      const res = await fetch(url, { mode: "cors" });
      if (!res.ok) return null;
      return await createImageBitmap(await res.blob());
    } catch { return null; }
  }

  function wrap(ctx, text, maxWidth, maxLines) {
    const words = String(text).split(/\s+/);
    const lines = [];
    let line = "";
    for (const word of words) {
      const test = line ? `${line} ${word}` : word;
      if (ctx.measureText(test).width > maxWidth && line) { lines.push(line); line = word; }
      else line = test;
    }
    if (line) lines.push(line);
    if (lines.length > maxLines) {
      lines.length = maxLines;
      let last = lines[maxLines - 1];
      while (ctx.measureText(last + "…").width > maxWidth && last.length) last = last.slice(0, -1);
      lines[maxLines - 1] = last.trimEnd() + "…";
    }
    return lines;
  }

  // A ticket stub with two half-circle bites on its sides, like the website's cards.
  function stub(ctx, x, y, w, h, biteY, r) {
    ctx.beginPath();
    ctx.moveTo(x + 32, y);
    ctx.arcTo(x + w, y, x + w, y + h, 32);
    ctx.lineTo(x + w, biteY - r);
    ctx.arc(x + w, biteY, r, -Math.PI / 2, Math.PI / 2, true);
    ctx.arcTo(x + w, y + h, x, y + h, 32);
    ctx.arcTo(x, y + h, x, y, 32);
    ctx.lineTo(x, biteY + r);
    ctx.arc(x, biteY, r, Math.PI / 2, -Math.PI / 2, true);
    ctx.arcTo(x, y, x + w, y, 32);
    ctx.closePath();
  }

  async function draw(card) {
    await document.fonts?.ready;
    const canvas = document.createElement("canvas");
    canvas.width = W; canvas.height = H;
    const ctx = canvas.getContext("2d");
    const display = '"Bricolage Grotesque", "Figtree", system-ui, sans-serif';
    const body = '"Figtree", system-ui, sans-serif';

    ctx.fillStyle = INK;
    ctx.fillRect(0, 0, W, H);

    // Brand
    ctx.fillStyle = DANFO;
    ctx.font = `800 52px ${display}`;
    ctx.fillText("Bash Event", 90, 150);

    // The stub
    const x = 90, y = 230, w = W - 180, h = 1380, photoH = 640;
    stub(ctx, x, y, w, h, y + photoH + 40, 34);
    ctx.save();
    ctx.clip();
    ctx.fillStyle = PAPER;
    ctx.fillRect(x, y, w, h);

    const photo = await loadImage(card.photoUrl);
    if (photo) {
      const scale = Math.max(w / photo.width, photoH / photo.height);
      const pw = photo.width * scale, ph = photo.height * scale;
      ctx.drawImage(photo, x + (w - pw) / 2, y + (photoH - ph) / 2, pw, ph);
    } else {
      ctx.fillStyle = card.color || "#3D43D6";
      ctx.fillRect(x, y, w, photoH);
      ctx.fillStyle = "rgba(255,255,255,.95)";
      ctx.font = `200px ${body}`;
      ctx.textAlign = "center";
      ctx.fillText(card.emoji || "🎉", x + w / 2, y + photoH / 2 + 70);
      ctx.textAlign = "left";
    }

    // Date badge
    ctx.fillStyle = DANFO;
    ctx.beginPath();
    ctx.roundRect(x + 40, y + 40, 170, 180, 24);
    ctx.fill();
    ctx.fillStyle = INK;
    ctx.textAlign = "center";
    ctx.font = `700 40px ${body}`;
    ctx.fillText(card.month, x + 125, y + 100);
    ctx.font = `800 92px ${display}`;
    ctx.fillText(card.day, x + 125, y + 190);
    ctx.textAlign = "left";

    // Perforation between photo and details
    ctx.strokeStyle = "rgba(21,23,43,.25)";
    ctx.setLineDash([18, 16]);
    ctx.lineWidth = 4;
    ctx.beginPath();
    ctx.moveTo(x + 50, y + photoH + 40);
    ctx.lineTo(x + w - 50, y + photoH + 40);
    ctx.stroke();
    ctx.setLineDash([]);

    // Details
    let ty = y + photoH + 150;
    ctx.fillStyle = INK;
    ctx.font = `800 84px ${display}`;
    for (const line of wrap(ctx, card.title, w - 120, 3)) { ctx.fillText(line, x + 60, ty); ty += 96; }
    ty += 16;
    ctx.font = `500 44px ${body}`;
    ctx.fillStyle = "#4A4D68";
    ctx.fillText(card.when, x + 60, ty); ty += 64;
    for (const line of wrap(ctx, card.where, w - 120, 2)) { ctx.fillText(line, x + 60, ty); ty += 58; }

    if (card.price) {
      ctx.font = `800 56px ${display}`;
      ctx.fillStyle = JADE;
      ctx.fillText(card.price, x + 60, y + h - 70);
    }
    ctx.restore();

    // Tagline + link
    ctx.fillStyle = "#FFFFFF";
    ctx.font = `800 60px ${display}`;
    ctx.fillText("Go together,", 90, 1720);
    ctx.fillStyle = DANFO;
    ctx.fillText("pay separately.", 90, 1790);
    ctx.fillStyle = "rgba(255,255,255,.7)";
    ctx.font = `500 34px ${body}`;
    ctx.fillText(card.host, 90, 1860);

    return new Promise(resolve => canvas.toBlob(resolve, "image/png"));
  }

  // Returns "shared", "downloaded" or "cancelled".
  async function share(card) {
    const blob = await draw(card);
    const file = new File([blob], `${card.fileName || "bash-event"}.png`, { type: "image/png" });
    const text = `${card.title} 🎉 ${card.url}`;

    if (navigator.canShare?.({ files: [file] })) {
      try {
        await navigator.share({ files: [file], text, title: card.title });
        return "shared";
      } catch (e) {
        if (e?.name === "AbortError") return "cancelled";
      }
    }
    const a = document.createElement("a");
    a.href = URL.createObjectURL(blob);
    a.download = file.name;
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 5000);
    try { await navigator.clipboard.writeText(text); } catch { /* not allowed: fine */ }
    return "downloaded";
  }

  return { share };
})();


// "Share link": the phone's share menu (WhatsApp, Instagram, SMS...). Returns
// "shared" | "cancelled" | "copied" (no share menu: link copied) | "blocked" (needs a fresh tap) | "failed".
window.bashShareLink = async ({ title, text, url }) => {
  if (navigator.share) {
    try { await navigator.share({ title, text, url }); return "shared"; }
    catch (e) {
      if (e?.name === "AbortError") return "cancelled";
      if (e?.name !== "NotAllowedError") return "failed";
      // NotAllowedError: the menu opened too long after the tap (iPhone Safari is strict).
      return "blocked";
    }
  }
  try { await navigator.clipboard.writeText(`${text} ${url}`); return "copied"; }
  catch { return "failed"; }
};
