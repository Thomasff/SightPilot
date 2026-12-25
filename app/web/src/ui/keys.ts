import type { HoldKey, Settings } from "../protocol";
import { t } from "../text";

type Hotkey = Settings["hotkey"];

const NAMES: Record<string, string> = {
  PageUp: "Page Up", PageDown: "Page Down", Up: "↑", Down: "↓", Left: "←", Right: "→",
};

const combo = (keys: string) => keys.split("+").map((k) => (k === "Space" ? t("keys.space") : NAMES[k] ?? k)).join(" + ");

export const keyText = (h: Hotkey) => (h.kind === "double" ? h.key : combo(h.keys));
export const hotkeyText = (h: Hotkey) => (h.kind === "double" ? t("keys.double", { key: h.key }) : keyText(h));

/** To tell someone to press it: Press Ctrl + Space, and then once more. */
export const press = (h: Hotkey) => t(h.kind === "double" ? "keys.pressDouble" : "keys.press", { keys: keyText(h) });
export const again = (h: Hotkey) => t(h.kind === "double" ? "keys.againDouble" : "keys.again");

/** What to hold to talk; null where that is not used. */
export const holdText = (h: HoldKey) => (h.kind === "key" ? t("keys.rightCtrl") : h.kind === "combo" ? combo(h.keys) : null);
