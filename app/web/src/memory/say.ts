import { t } from "../text";
import { either } from "../text/format";
import type { DraftRule, RuleForm } from "./data";

// Rules in plain words.

const KEYS: Record<string, string> = {
  ctrl: "Ctrl", shift: "Shift", alt: "Alt", win: "Win", enter: "Enter", esc: "Esc", tab: "Tab", delete: "Delete", backspace: "Backspace",
  up: "↑", down: "↓", left: "←", right: "→", home: "Home", end: "End", pageup: "Page Up", pagedown: "Page Down",
  insert: "Insert", minus: "-", equal: "=", grave: "`",
};
export const sayKey = (combo: string) =>
  combo.trim().split("+").map((k) => (k.trim().toLowerCase() === "space" ? t("keys.space") : undefined) ?? KEYS[k.trim().toLowerCase()] ?? (k.length <= 3 ? k.trim().toUpperCase() : k.trim())).join(" + ");

/** What the assistant is about to do when a rule stops it: click a button with “Send” in its name, or press Enter. */
export function sayWhen(r: Partial<RuleForm>) {
  const names = r.names ?? [], keys = r.keys ?? [];   // the file may say null
  if (names.length + keys.length === 0) return t("rules.when.screen");   // the only one about neither
  return t(names.length === 0 ? "rules.when.keys" : keys.length === 0 ? "rules.when.names" : "rules.when.both",
    { names: either(names.map((n) => `“${n}”`)), keys: either(keys.map(sayKey)) });
}

/** The rule's app, as the user calls it. */
export const called = (r: DraftRule) => r.appName ?? r.app ?? "";

/** What a rule no longer stops after a change, or null if it stops as much as before. */
export function loosened(was?: DraftRule, now?: DraftRule): string | null {
  if (!was?.on) return null;
  if (!now?.on) return t(was.app ? `rules.gone.${was.then}In` : `rules.gone.${was.then}`, { app: called(was), when: sayWhen(was) });
  const gone = (a: string[] = [], b: string[] = []) => a.filter((x) => !b.includes(x));
  const names = gone(was.names, now.names).map((n) => `“${n}”`);
  const keys = gone(was.keys, now.keys).map(sayKey);
  const less = [
    names.length + keys.length > 0 && t("rules.less.not", { what: either([...names, ...keys]) }),
    now.app && now.app !== was.app && (was.app ? t("rules.less.not", { what: `“${called(was)}”` }) : t("rules.less.only", { app: called(now) })),
    was.then === "block" && now.then === "ask" && t("rules.less.ask"),
  ].filter(Boolean);
  return less.length > 0 ? t("rules.less.all", { less: less.join(t("common.semicolon")) }) : null;
}
