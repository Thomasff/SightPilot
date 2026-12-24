import type { HoldKey, Settings } from "../protocol";

type Hotkey = Settings["hotkey"];

const NAMES: Record<string, string> = {
  Space: "空格", PageUp: "Page Up", PageDown: "Page Down", Up: "↑", Down: "↓", Left: "←", Right: "→",
};

const combo = (keys: string) => keys.split("+").map((k) => NAMES[k] ?? k).join(" + ");

export const keyText = (h: Hotkey) => (h.kind === "double" ? h.key : combo(h.keys));
export const hotkeyText = (h: Hotkey) => (h.kind === "double" ? `双击 ${h.key}` : keyText(h));

/** To tell someone to press it: 按 Ctrl + 空格, and then 再按一次. */
export const press = (h: Hotkey) => (h.kind === "double" ? hotkeyText(h) : `按 ${keyText(h)}`);
export const again = (h: Hotkey) => (h.kind === "double" ? "再双击一次" : "再按一次");

/** What to hold to talk; null where that is not used. */
export const holdText = (h: HoldKey) => (h.kind === "key" ? "右 Ctrl" : h.kind === "combo" ? combo(h.keys) : null);
