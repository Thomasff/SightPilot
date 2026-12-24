import type { DraftRule, RuleForm } from "./data";

// Rules in plain words.

const KEYS: Record<string, string> = {
  ctrl: "Ctrl", shift: "Shift", alt: "Alt", win: "Win", enter: "Enter", esc: "Esc", tab: "Tab", delete: "Delete", backspace: "Backspace",
  space: "空格", up: "↑", down: "↓", left: "←", right: "→", home: "Home", end: "End", pageup: "Page Up", pagedown: "Page Down",
  insert: "Insert", minus: "-", equal: "=", grave: "`",
};
export const sayKey = (combo: string) =>
  combo.trim().split("+").map((k) => KEYS[k.trim().toLowerCase()] ?? (k.length <= 3 ? k.trim().toUpperCase() : k.trim())).join(" + ");

/** 点名称里有“发送”的按钮，或按 Enter 时 */
export function sayWhen(r: Partial<RuleForm>) {
  const names = r.names?.length && `点名称里有${r.names.map((n) => `“${n}”`).join("、")}的按钮`;
  const keys = r.keys?.length && `按 ${r.keys.map(sayKey).join("、")}`;
  return [names, keys].filter(Boolean).join("，或") + (keys ? " 时" : "时");
}
export const sayThen = { ask: "先问你", block: "直接拦下" };

/** What a rule no longer stops after a change, or null if it stops as much as before. */
export function loosened(was?: DraftRule, now?: DraftRule): string | null {
  if (!was?.on) return null;
  if (!now?.on) return `以后助手${was.app ? `在“${was.app}”里` : ""}要${sayWhen(was)}，这条规则不会再${was.then === "ask" ? "让它先问你" : "拦下"}。`;
  const gone = (a: string[] = [], b: string[] = []) => a.filter((x) => !b.includes(x));
  const names = gone(was.names, now.names).map((n) => `“${n}”`);
  const keys = gone(was.keys, now.keys).map(sayKey);
  const less = [
    names.length + keys.length > 0 && `不再管${[...names, ...keys].join("、")}`,
    now.app && now.app !== was.app && (was.app ? `不再管“${was.app}”` : `只管“${now.app}”，不再管别的软件`),
    was.then === "block" && now.then === "ask" && "碰到时改为先问你，不再直接拦下",
  ].filter(Boolean);
  return less.length > 0 ? `以后${less.join("；")}。` : null;
}
