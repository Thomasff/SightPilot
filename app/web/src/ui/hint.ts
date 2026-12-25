// What a control is for, shown while the mouse rests on it: put the words in `data-hint`,
// and add `data-hint-now` for them to be there at once, where an icon alone has to be understood. The browser's own `title`
// opens a system window that shows up in screenshots, which our interface must not.

const REST_MS = 450;
const GAP = 6;

const box = document.createElement("div");
box.className = "hover-hint";
box.setAttribute("aria-hidden", "true");   // controls have names of their own
box.hidden = true;
document.body.append(box);

let over: Element | null = null;
let timer: number | undefined;

function hide() {
  clearTimeout(timer);
  over = null;
  box.hidden = true;
}

/** Says something beside a control that was just used, until the mouse moves on or something is pressed. */
export function tell(el: Element, text: string) {
  hide();
  over = el;
  show(text);
}

function show(text = over?.isConnected && over.getAttribute("data-hint")) {
  if (!text) return hide();
  box.textContent = text;
  box.hidden = false;
  // The bar's window shows nothing outside the bar itself.
  const room = (document.querySelector(".bar") ?? document.documentElement).getBoundingClientRect();
  const at = over!.getBoundingClientRect();
  const { width, height } = box.getBoundingClientRect();
  let left = at.left + (at.width - width) / 2;
  let top = at.bottom + GAP;
  if (top + height > room.bottom) top = at.top - GAP - height;
  if (top < room.top) {
    // Neither below nor above: beside the row of buttons it belongs to.
    const row = (over!.closest(".buttons") ?? over!).getBoundingClientRect();
    left = row.left - GAP - width >= room.left ? row.left - GAP - width : row.right + GAP;
    top = at.top + (at.height - height) / 2;
  }
  box.style.left = `${Math.max(room.left + GAP, Math.min(left, room.right - GAP - width))}px`;
  box.style.top = `${top}px`;
}

document.addEventListener("pointerover", (e) => {
  const now = (e.target as Element).closest("[data-hint]");
  if (now === over) return;
  hide();
  over = now;
  if (now?.hasAttribute("data-hint-now")) show();
  else if (now) timer = window.setTimeout(() => show(), REST_MS);
});
document.documentElement.addEventListener("pointerleave", hide);
for (const type of ["pointerdown", "keydown", "wheel"]) document.addEventListener(type, hide, { capture: true, passive: true });
